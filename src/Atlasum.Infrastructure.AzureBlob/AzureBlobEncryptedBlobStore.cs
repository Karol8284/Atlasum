using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Atlasum.Vault;

namespace Atlasum.Infrastructure.AzureBlob;

/// <summary>
/// Azure Blob REST adapter for ciphertext packages using container SAS or delegated HTTP auth.
/// </summary>
public sealed class AzureBlobEncryptedBlobStore : IEncryptedBlobStore
{
    private readonly HttpClient _httpClient;
    private readonly Uri _containerUri;
    private readonly string _manifestRoot;

    /// <summary>
    /// Creates an Azure Blob adapter. The caller owns SAS/delegated credential lifetime.
    /// </summary>
    public AzureBlobEncryptedBlobStore(
        HttpClient httpClient,
        Uri containerUri,
        string manifestRoot)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _containerUri = containerUri ?? throw new ArgumentNullException(nameof(containerUri));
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
                        "The Azure package conflicts with an existing generation.");
                }

                var verification = await VerifyAsync(package, cancellationToken);
                if (!verification.IsValid)
                {
                    throw new VaultCorruptedException(
                        "The existing Azure ciphertext failed verification.");
                }

                return CreateReceipt(package, existing.State);
            }

            var pendingName = GetPendingName(package);
            const int blockSize = 1024 * 1024;
            var blockIds = new List<string>();
            var offset = 0;
            var blockIndex = 0;
            while (offset < bytes.Length)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var length = Math.Min(blockSize, bytes.Length - offset);
                var blockId = Convert.ToBase64String(
                    Encoding.ASCII.GetBytes($"atlasum-{blockIndex:D8}"));
                blockIds.Add(blockId);
                var blockUri = AppendQuery(
                    GetBlobUri(pendingName),
                    $"comp=block&blockid={Uri.EscapeDataString(blockId)}");
                using var request = new HttpRequestMessage(
                    HttpMethod.Put,
                    blockUri);
                request.Content = new ByteArrayContent(
                    bytes.AsSpan(offset, length).ToArray());
                request.Content.Headers.ContentLength = length;
                using var response = await _httpClient.SendAsync(
                    request,
                    cancellationToken);
                if (!response.IsSuccessStatusCode)
                {
                    throw await CreateAzureExceptionAsync(
                        "Azure block upload failed.",
                        response,
                        cancellationToken);
                }

                offset += length;
                blockIndex++;
            }

            var blockListXml =
                "<BlockList>" +
                string.Concat(blockIds.Select(id =>
                    $"<Latest>{id}</Latest>")) +
                "</BlockList>";
            var blockListUri = AppendQuery(
                GetBlobUri(pendingName),
                "comp=blocklist");
            using var blockListRequest = new HttpRequestMessage(
                HttpMethod.Put,
                blockListUri);
            blockListRequest.Headers.Add(
                "x-ms-meta-sha256",
                package.ContentHash);
            blockListRequest.Headers.Add(
                "x-ms-meta-object-id",
                package.ObjectId.ToString("D"));
            blockListRequest.Headers.Add(
                "x-ms-meta-generation",
                package.Generation.ToString());
            blockListRequest.Content = new StringContent(
                blockListXml,
                Encoding.UTF8,
                "application/xml");
            using var blockListResponse = await _httpClient.SendAsync(
                blockListRequest,
                cancellationToken);
            if (!blockListResponse.IsSuccessStatusCode)
            {
                throw await CreateAzureExceptionAsync(
                    "Azure blocklist commit failed.",
                    blockListResponse,
                    cancellationToken);
            }

            await WriteManifestAsync(
                package,
                new AzureBlobManifest(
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
                "The Azure encrypted object is not committed.");
        }

        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            GetBlobUri(GetCommittedName(objectId, generation)));
        request.Headers.Range =
            new System.Net.Http.Headers.RangeHeaderValue(offset, offset + length - 1);
        using var response = await _httpClient.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
        if (response.StatusCode is not (
            HttpStatusCode.OK or HttpStatusCode.PartialContent))
        {
            throw await CreateAzureExceptionAsync(
                "The Azure ciphertext range could not be downloaded.",
                response,
                cancellationToken);
        }

        var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        try
        {
            if (bytes.LongLength != length)
            {
                throw new VaultCorruptedException(
                    "The Azure ciphertext range length was truncated.");
            }

            var slice = bytes.ToArray();
            return new MemoryStream(slice, writable: false);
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
                "The Azure package manifest is missing.");
        }

        var blobName = manifest.State == EncryptedBlobState.Committed
            ? GetCommittedName(package.ObjectId, package.Generation)
            : GetPendingName(package);
        using var request = new HttpRequestMessage(
            HttpMethod.Head,
            GetBlobUri(blobName));
        using var response = await _httpClient.SendAsync(
            request,
            cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return new EncryptedBlobVerificationResult(
                false,
                manifest.State,
                "The Azure ciphertext blob is missing.");
        }

        var length = response.Content.Headers.ContentLength;
        var sha = response.Headers.TryGetValues(
            "x-ms-meta-sha256",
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
            valid ? null : "The Azure ciphertext metadata differs from the package.");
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
                "A committed Azure blob cannot be deleted as pending.");
        }

        using var request = new HttpRequestMessage(
            HttpMethod.Delete,
            GetBlobUri(GetPendingName(manifest.Package)));
        using var response = await _httpClient.SendAsync(
            request,
            cancellationToken);
        if (!response.IsSuccessStatusCode &&
            response.StatusCode != HttpStatusCode.NotFound)
        {
            throw await CreateAzureExceptionAsync(
                "The pending Azure blob could not be deleted.",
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
                "The Azure encrypted package has not been prepared.");
        }

        if (manifest.Package.ContentHash != package.ContentHash ||
            manifest.Package.Length != package.Length ||
            manifest.Package.EncryptionEpoch != package.EncryptionEpoch)
        {
            throw new VaultMediaException(
                MediaFailureState.Corrupted,
                "The Azure commit package conflicts with pending state.");
        }

        if (manifest.State == EncryptedBlobState.Committed)
        {
            var replay = await VerifyAsync(package, cancellationToken);
            if (!replay.IsValid)
            {
                throw new VaultCorruptedException(
                    "The committed Azure blob failed replay verification.");
            }

            return CreateReceipt(package, EncryptedBlobState.Committed);
        }

        var verification = await VerifyAsync(package, cancellationToken);
        if (!verification.IsValid)
        {
            throw new VaultCorruptedException(
                "The pending Azure blob cannot be committed.");
        }

        var pendingName = GetPendingName(package);
        var committedName = GetCommittedName(
            package.ObjectId,
            package.Generation);
        using (var destinationRequest = new HttpRequestMessage(
                   HttpMethod.Head,
                   GetBlobUri(committedName)))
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
                        "x-ms-meta-sha256",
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
                        "The Azure committed destination conflicts with the package.");
                }

                await WriteManifestAsync(
                    package,
                    new AzureBlobManifest(
                        package,
                        EncryptedBlobState.Committed,
                        committedName,
                        null),
                    cancellationToken);
                return CreateReceipt(package, EncryptedBlobState.Committed);
            }

            if (destinationResponse.StatusCode != HttpStatusCode.NotFound)
            {
                throw await CreateAzureExceptionAsync(
                    "The Azure committed destination could not be checked.",
                    destinationResponse,
                    cancellationToken);
            }
        }

        using var copyRequest = new HttpRequestMessage(
            HttpMethod.Put,
            GetBlobUri(committedName));
        copyRequest.Headers.Add("If-None-Match", "*");
        copyRequest.Headers.Add(
            "x-ms-copy-source",
            GetBlobUri(pendingName).AbsoluteUri);
        using var copyResponse = await _httpClient.SendAsync(
            copyRequest,
            cancellationToken);
        if (copyResponse.StatusCode is not (
            HttpStatusCode.Accepted or
            HttpStatusCode.OK or
            HttpStatusCode.Created))
        {
            throw await CreateAzureExceptionAsync(
                "The Azure pending blob could not be committed.",
                copyResponse,
                cancellationToken);
        }

        await WriteManifestAsync(
            package,
            new AzureBlobManifest(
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
                        "The Azure ciphertext ended before the package length.");
                }

                hash.AppendData(bytes, offset, read);
                offset += read;
            }

            var extra = new byte[1];
            if (await ciphertext.ReadAsync(extra, cancellationToken) != 0)
            {
                throw new VaultMediaException(
                    MediaFailureState.ObjectSizeLimitExceeded,
                    "The Azure ciphertext exceeds the package length.");
            }

            var actual = Convert.ToHexStringLower(hash.GetHashAndReset());
            if (!CryptographicOperations.FixedTimeEquals(
                    Encoding.ASCII.GetBytes(actual),
                    Encoding.ASCII.GetBytes(package.ContentHash)))
            {
                throw new VaultMediaException(
                    MediaFailureState.Corrupted,
                    "The Azure ciphertext hash differs from the package.");
            }

            return bytes;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(bytes);
            throw;
        }
    }

    private Uri GetBlobUri(string blobName)
    {
        var baseValue = _containerUri.AbsoluteUri.TrimEnd('/') +
            "/" + Uri.EscapeDataString(blobName);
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

    private async Task<AzureBlobManifest?> ReadManifestAsync(
        EncryptedObjectPackage package,
        CancellationToken cancellationToken) =>
        await ReadManifestByIdAsync(
            package.ObjectId,
            package.Generation,
            cancellationToken);

    private async Task<AzureBlobManifest?> ReadManifestByIdAsync(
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
        return await JsonSerializer.DeserializeAsync<AzureBlobManifest>(
            stream,
            cancellationToken: cancellationToken);
    }

    private async Task WriteManifestAsync(
        EncryptedObjectPackage package,
        AzureBlobManifest manifest,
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

    private static async Task<Exception> CreateAzureExceptionAsync(
        string message,
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        await response.Content.ReadAsStringAsync(cancellationToken);
        return new VaultUnavailableException(
            $"{message} HTTP {(int)response.StatusCode}: " +
            (string.IsNullOrWhiteSpace(response.ReasonPhrase)
                ? "Azure Blob response redacted."
                : "Azure Blob response redacted."));
    }

    private sealed record AzureBlobManifest(
        EncryptedObjectPackage Package,
        EncryptedBlobState State,
        string BlobName,
        string? ETag);
}
