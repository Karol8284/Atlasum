using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Atlasum.Vault;

namespace Atlasum.Infrastructure.S3;

/// <summary>
/// S3/presigned-URL adapter for ciphertext packages.
/// </summary>
public sealed class S3EncryptedBlobStore : IEncryptedBlobStore
{
    private readonly HttpClient _httpClient;
    private readonly Uri _bucketUri;
    private readonly string _manifestRoot;

    /// <summary>
    /// Creates an S3 adapter. The caller supplies a presigned/S3-compatible HttpClient.
    /// </summary>
    public S3EncryptedBlobStore(
        HttpClient httpClient,
        Uri bucketUri,
        string manifestRoot)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _bucketUri = bucketUri ?? throw new ArgumentNullException(nameof(bucketUri));
        ArgumentException.ThrowIfNullOrWhiteSpace(manifestRoot);
        _manifestRoot = Path.GetFullPath(manifestRoot);
        Directory.CreateDirectory(_manifestRoot);
    }

    /// <inheritdoc />
    public async Task<EncryptedBlobReceipt> PutAsync(
        EncryptedObjectPackage package,
        Stream ciphertext,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(package);
        ArgumentNullException.ThrowIfNull(ciphertext);
        var bytes = await ReadCiphertextAsync(
            ciphertext,
            package,
            cancellationToken);
        try
        {
            var existing = await ReadManifestAsync(package, cancellationToken);
            if (existing is not null)
            {
                if (existing.Package.ContentHash != package.ContentHash ||
                    existing.Package.Length != package.Length)
                {
                    throw new VaultMediaException(
                        MediaFailureState.Corrupted,
                        "The S3 package conflicts with an existing generation.");
                }

                var verification = await VerifyAsync(package, cancellationToken);
                if (!verification.IsValid)
                {
                    throw new VaultCorruptedException(
                        "The existing S3 ciphertext failed verification.");
                }

                return CreateReceipt(package, existing.State);
            }

            var pendingName = GetPendingName(package);
            var initiateUri = AppendQuery(GetObjectUri(pendingName), "uploads=");
            using var initiateRequest = new HttpRequestMessage(
                HttpMethod.Post,
                initiateUri);
            initiateRequest.Headers.Add(
                "x-amz-meta-sha256",
                package.ContentHash);
            initiateRequest.Headers.Add(
                "x-amz-meta-object-id",
                package.ObjectId.ToString("D"));
            initiateRequest.Headers.Add(
                "x-amz-meta-generation",
                package.Generation.ToString());
            using var initiateResponse = await _httpClient.SendAsync(
                initiateRequest,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);
            if (!initiateResponse.IsSuccessStatusCode)
            {
                throw await CreateS3ExceptionAsync(
                    "S3 multipart upload could not be initiated.",
                    initiateResponse,
                    cancellationToken);
            }

            await using var initiateBody = await initiateResponse.Content.ReadAsStreamAsync(
                cancellationToken);
            var initiateXml = await XDocument.LoadAsync(
                initiateBody,
                LoadOptions.None,
                cancellationToken);
            var uploadId = initiateXml.Descendants()
                .Single(element => element.Name.LocalName == "UploadId")
                .Value;

            const int partSize = 1024 * 1024;
            var parts = new List<(int Number, string ETag)>();
            var offset = 0;
            var partNumber = 1;
            while (offset < bytes.Length)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var length = Math.Min(partSize, bytes.Length - offset);
                var partUri = AppendQuery(
                    GetObjectUri(pendingName),
                    $"partNumber={partNumber}&uploadId={Uri.EscapeDataString(uploadId)}");
                using var partRequest = new HttpRequestMessage(
                    HttpMethod.Put,
                    partUri);
                partRequest.Content = new ByteArrayContent(
                    bytes.AsSpan(offset, length).ToArray());
                partRequest.Content.Headers.ContentLength = length;
                using var partResponse = await _httpClient.SendAsync(
                    partRequest,
                    cancellationToken);
                if (!partResponse.IsSuccessStatusCode)
                {
                    throw await CreateS3ExceptionAsync(
                        "S3 multipart part upload failed.",
                        partResponse,
                        cancellationToken);
                }

                var etag = partResponse.Headers.ETag?.Tag ??
                    $"\"synthetic-part-{partNumber}\"";
                parts.Add((partNumber, etag));
                offset += length;
                partNumber++;
            }

            var completeXml =
                new XElement(
                    "CompleteMultipartUpload",
                    parts.Select(part =>
                        new XElement(
                            "Part",
                            new XElement("PartNumber", part.Number),
                            new XElement("ETag", part.ETag))));
            var completeUri = AppendQuery(
                GetObjectUri(pendingName),
                $"uploadId={Uri.EscapeDataString(uploadId)}");
            using var completeRequest = new HttpRequestMessage(
                HttpMethod.Post,
                completeUri);
            completeRequest.Content = new StringContent(
                completeXml.ToString(SaveOptions.DisableFormatting),
                Encoding.UTF8,
                "application/xml");
            using var completeResponse = await _httpClient.SendAsync(
                completeRequest,
                cancellationToken);
            if (!completeResponse.IsSuccessStatusCode)
            {
                throw await CreateS3ExceptionAsync(
                    "S3 multipart upload could not be completed.",
                    completeResponse,
                    cancellationToken);
            }

            await WriteManifestAsync(
                package,
                new S3BlobManifest(
                    package,
                    EncryptedBlobState.Pending,
                    pendingName,
                    null),
                cancellationToken);
            return CreateReceipt(package, EncryptedBlobState.Pending);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    /// <inheritdoc />
    public async Task<Stream> GetRangeAsync(
        Guid objectId,
        ulong generation,
        long offset,
        long length,
        CancellationToken cancellationToken = default)
    {
        var manifest = await ReadManifestByIdAsync(
            objectId,
            generation,
            cancellationToken);
        if (manifest is null ||
            manifest.State != EncryptedBlobState.Committed)
        {
            throw new VaultUnavailableException(
                "The S3 encrypted object is not committed.");
        }

        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            GetObjectUri(GetCommittedName(objectId, generation)));
        request.Headers.Range =
            new System.Net.Http.Headers.RangeHeaderValue(offset, offset + length - 1);
        using var response = await _httpClient.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
        if (response.StatusCode is not (
            HttpStatusCode.OK or HttpStatusCode.PartialContent))
        {
            throw await CreateS3ExceptionAsync(
                "The S3 ciphertext range could not be downloaded.",
                response,
                cancellationToken);
        }

        var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        try
        {
            if (bytes.LongLength != length)
            {
                throw new VaultCorruptedException(
                    "The S3 ciphertext range length was truncated.");
            }

            return new MemoryStream(bytes.ToArray(), writable: false);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    /// <inheritdoc />
    public async Task<EncryptedBlobVerificationResult> VerifyAsync(
        EncryptedObjectPackage package,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(package);
        var manifest = await ReadManifestAsync(package, cancellationToken);
        if (manifest is null)
        {
            return new EncryptedBlobVerificationResult(
                false,
                EncryptedBlobState.Pending,
                "The S3 package manifest is missing.");
        }

        var name = manifest.State == EncryptedBlobState.Committed
            ? GetCommittedName(package.ObjectId, package.Generation)
            : GetPendingName(package);
        using var request = new HttpRequestMessage(
            HttpMethod.Head,
            GetObjectUri(name));
        using var response = await _httpClient.SendAsync(
            request,
            cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return new EncryptedBlobVerificationResult(
                false,
                manifest.State,
                "The S3 ciphertext object is missing.");
        }

        var length = response.Content.Headers.ContentLength;
        var sha = response.Headers.TryGetValues(
            "x-amz-meta-sha256",
            out var shaValues)
            ? shaValues.FirstOrDefault()
            : null;
        var valid = length == package.Length &&
            string.Equals(
                sha,
                package.ContentHash,
                StringComparison.OrdinalIgnoreCase);
        return new EncryptedBlobVerificationResult(
            valid,
            manifest.State,
            valid ? null : "The S3 ciphertext metadata differs from the package.");
    }

    /// <inheritdoc />
    public async Task DeletePendingAsync(
        Guid objectId,
        ulong generation,
        CancellationToken cancellationToken = default)
    {
        var manifest = await ReadManifestByIdAsync(
            objectId,
            generation,
            cancellationToken);
        if (manifest is null)
        {
            return;
        }

        if (manifest.State == EncryptedBlobState.Committed)
        {
            throw new InvalidOperationException(
                "A committed S3 object cannot be deleted as pending.");
        }

        using var request = new HttpRequestMessage(
            HttpMethod.Delete,
            GetObjectUri(GetPendingName(manifest.Package)));
        using var response = await _httpClient.SendAsync(
            request,
            cancellationToken);
        if (!response.IsSuccessStatusCode &&
            response.StatusCode != HttpStatusCode.NotFound)
        {
            throw await CreateS3ExceptionAsync(
                "The pending S3 ciphertext could not be deleted.",
                response,
                cancellationToken);
        }

        await DeleteManifestAsync(manifest.Package, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<EncryptedBlobReceipt> CommitAsync(
        EncryptedObjectPackage package,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(package);
        var manifest = await ReadManifestAsync(package, cancellationToken);
        if (manifest is null)
        {
            throw new VaultUnavailableException(
                "The S3 encrypted package has not been prepared.");
        }

        if (manifest.Package.ContentHash != package.ContentHash ||
            manifest.Package.Length != package.Length ||
            manifest.Package.EncryptionEpoch != package.EncryptionEpoch)
        {
            throw new VaultMediaException(
                MediaFailureState.Corrupted,
                "The S3 commit package conflicts with pending state.");
        }

        if (manifest.State == EncryptedBlobState.Committed)
        {
            var replay = await VerifyAsync(package, cancellationToken);
            if (!replay.IsValid)
            {
                throw new VaultCorruptedException(
                    "The committed S3 ciphertext failed replay verification.");
            }

            return CreateReceipt(package, EncryptedBlobState.Committed);
        }

        var verification = await VerifyAsync(package, cancellationToken);
        if (!verification.IsValid)
        {
            throw new VaultCorruptedException(
                "The pending S3 ciphertext cannot be committed.");
        }

        var pendingName = GetPendingName(package);
        var committedName = GetCommittedName(
            package.ObjectId,
            package.Generation);
        using (var destinationRequest = new HttpRequestMessage(
                   HttpMethod.Head,
                   GetObjectUri(committedName)))
        using (var destinationResponse = await _httpClient.SendAsync(
                   destinationRequest,
                   cancellationToken))
        {
            if (destinationResponse.StatusCode == HttpStatusCode.OK)
            {
                var destinationLength =
                    destinationResponse.Content.Headers.ContentLength;
                var destinationHash =
                    destinationResponse.Headers.TryGetValues(
                        "x-amz-meta-sha256",
                        out var hashValues)
                        ? hashValues.FirstOrDefault()
                        : null;
                if (destinationLength != package.Length ||
                    !string.Equals(
                        destinationHash,
                        package.ContentHash,
                        StringComparison.OrdinalIgnoreCase))
                {
                    throw new VaultMediaException(
                        MediaFailureState.Corrupted,
                        "The S3 committed destination conflicts with the package.");
                }

                await WriteManifestAsync(
                    package,
                    new S3BlobManifest(
                        package,
                        EncryptedBlobState.Committed,
                        committedName,
                        null),
                    cancellationToken);
                return CreateReceipt(package, EncryptedBlobState.Committed);
            }

            if (destinationResponse.StatusCode != HttpStatusCode.NotFound)
            {
                throw await CreateS3ExceptionAsync(
                    "The S3 committed destination could not be checked.",
                    destinationResponse,
                    cancellationToken);
            }
        }

        using var copyRequest = new HttpRequestMessage(
            HttpMethod.Put,
            GetObjectUri(committedName));
        copyRequest.Headers.Add("If-None-Match", "*");
        copyRequest.Headers.Add(
            "x-amz-copy-source",
            GetObjectUri(pendingName).AbsolutePath);
        copyRequest.Headers.Add(
            "x-amz-meta-sha256",
            package.ContentHash);
        copyRequest.Headers.Add(
            "x-amz-meta-object-id",
            package.ObjectId.ToString("D"));
        copyRequest.Headers.Add(
            "x-amz-meta-generation",
            package.Generation.ToString());
        using var copyResponse = await _httpClient.SendAsync(
            copyRequest,
            cancellationToken);
        if (!copyResponse.IsSuccessStatusCode)
        {
            throw await CreateS3ExceptionAsync(
                "The S3 pending ciphertext could not be committed.",
                copyResponse,
                cancellationToken);
        }

        await WriteManifestAsync(
            package,
            new S3BlobManifest(
                package,
                EncryptedBlobState.Committed,
                committedName,
                null),
            cancellationToken);
        return CreateReceipt(package, EncryptedBlobState.Committed);
    }

    private async Task<byte[]> ReadCiphertextAsync(
        Stream ciphertext,
        EncryptedObjectPackage package,
        CancellationToken cancellationToken)
    {
        var bytes = GC.AllocateUninitializedArray<byte>((int)package.Length);
        var offset = 0;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        try
        {
            while (offset < bytes.Length)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var read = await ciphertext.ReadAsync(
                    bytes.AsMemory(offset, bytes.Length - offset),
                    cancellationToken);
                if (read == 0)
                {
                    throw new VaultMediaException(
                        MediaFailureState.Corrupted,
                        "The S3 ciphertext ended before the package length.");
                }

                hash.AppendData(bytes, offset, read);
                offset += read;
            }

            var extra = new byte[1];
            if (await ciphertext.ReadAsync(extra, cancellationToken) != 0)
            {
                throw new VaultMediaException(
                    MediaFailureState.ObjectSizeLimitExceeded,
                    "The S3 ciphertext exceeds the package length.");
            }

            var actual = Convert.ToHexStringLower(hash.GetHashAndReset());
            if (!CryptographicOperations.FixedTimeEquals(
                    Encoding.ASCII.GetBytes(actual),
                    Encoding.ASCII.GetBytes(package.ContentHash)))
            {
                throw new VaultMediaException(
                    MediaFailureState.Corrupted,
                    "The S3 ciphertext hash differs from the package.");
            }

            return bytes;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(bytes);
            throw;
        }
    }

    private Uri GetObjectUri(string objectName)
    {
        var baseValue = _bucketUri.AbsoluteUri.TrimEnd('/') +
            "/" + Uri.EscapeDataString(objectName);
        return new Uri(baseValue);
    }

    private static Uri AppendQuery(Uri uri, string query)
    {
        var builder = new UriBuilder(uri);
        builder.Query = string.IsNullOrWhiteSpace(builder.Query)
            ? query
            : builder.Query.TrimStart('?') + "&" + query;
        return builder.Uri;
    }

    private static string GetPendingName(EncryptedObjectPackage package) =>
        $"{package.ObjectId:N}-g{package.Generation}.pending";

    private static string GetCommittedName(Guid objectId, ulong generation) =>
        $"{objectId:N}-g{generation}.blob";

    private static EncryptedBlobReceipt CreateReceipt(
        EncryptedObjectPackage package,
        EncryptedBlobState state) =>
        new(
            package.ObjectId,
            package.Generation,
            $"{package.ObjectId:N}-g{package.Generation}",
            package.ContentHash,
            state);

    private string GetManifestPath(Guid objectId, ulong generation) =>
        Path.Combine(
            _manifestRoot,
            objectId.ToString("N"),
            $"{generation}.json");

    private async Task<S3BlobManifest?> ReadManifestAsync(
        EncryptedObjectPackage package,
        CancellationToken cancellationToken) =>
        await ReadManifestByIdAsync(
            package.ObjectId,
            package.Generation,
            cancellationToken);

    private async Task<S3BlobManifest?> ReadManifestByIdAsync(
        Guid objectId,
        ulong generation,
        CancellationToken cancellationToken)
    {
        var path = GetManifestPath(objectId, generation);
        if (!File.Exists(path))
        {
            return null;
        }

        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 4096,
            FileOptions.Asynchronous);
        return await JsonSerializer.DeserializeAsync<S3BlobManifest>(
            stream,
            cancellationToken: cancellationToken);
    }

    private async Task WriteManifestAsync(
        EncryptedObjectPackage package,
        S3BlobManifest manifest,
        CancellationToken cancellationToken)
    {
        var path = GetManifestPath(package.ObjectId, package.Generation);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporaryPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(
                             temporaryPath,
                             FileMode.CreateNew,
                             FileAccess.ReadWrite,
                             FileShare.None,
                             bufferSize: 4096,
                             FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await JsonSerializer.SerializeAsync(
                    stream,
                    manifest,
                    cancellationToken: cancellationToken);
                await stream.FlushAsync(cancellationToken);
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            try
            {
                File.Delete(temporaryPath);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private async Task DeleteManifestAsync(
        EncryptedObjectPackage package,
        CancellationToken cancellationToken)
    {
        var path = GetManifestPath(package.ObjectId, package.Generation);
        await Task.CompletedTask;
        cancellationToken.ThrowIfCancellationRequested();
        File.Delete(path);
    }

    private static async Task<Exception> CreateS3ExceptionAsync(
        string message,
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        await response.Content.ReadAsStringAsync(cancellationToken);
        return new VaultUnavailableException(
            $"{message} HTTP {(int)response.StatusCode}: " +
            (string.IsNullOrWhiteSpace(response.ReasonPhrase)
                ? "S3 response redacted."
                : "S3 response redacted."));
    }

    private sealed record S3BlobManifest(
        EncryptedObjectPackage Package,
        EncryptedBlobState State,
        string BlobName,
        string? ETag);
}
