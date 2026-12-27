using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Atlasum.Vault;

namespace Atlasum.Infrastructure.OneDrive;

/// <summary>
/// Microsoft Graph app-folder adapter for provider-neutral encrypted blobs.
/// </summary>
public sealed class OneDriveEncryptedBlobStore : IEncryptedBlobStore
{
    private const string GraphBase = "https://graph.microsoft.com/v1.0";
    private readonly HttpClient _httpClient;
    private readonly string _manifestRoot;

    /// <summary>
    /// Creates a OneDrive adapter. The caller owns OAuth bearer-token lifetime.
    /// </summary>
    public OneDriveEncryptedBlobStore(
        HttpClient httpClient,
        string manifestRoot)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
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
            var existingManifest = await ReadManifestAsync(
                package,
                cancellationToken);
            if (existingManifest is not null)
            {
                if (existingManifest.Package.ContentHash != package.ContentHash ||
                    existingManifest.Package.Length != package.Length)
                {
                    throw new VaultMediaException(
                        MediaFailureState.Corrupted,
                        "The OneDrive package conflicts with an existing generation.");
                }

                var existing = await GetRemoteMetadataAsync(
                    package,
                    cancellationToken);
                if (existing is null)
                {
                    await DeleteManifestAsync(package, cancellationToken);
                }
                else
                {
                    var verification = await VerifyPackageAsync(
                        package,
                        existing,
                        cancellationToken);
                    if (!verification.IsValid)
                    {
                        throw new VaultCorruptedException(
                            "The existing OneDrive ciphertext failed verification.");
                    }

                    return CreateReceipt(
                        package,
                        existing,
                        existingManifest.State);
                }
            }

            var existingRemoteBeforeUpload = await GetRemoteMetadataAsync(
                package,
                cancellationToken);
            if (existingRemoteBeforeUpload is not null)
            {
                var verification = await VerifyPackageAsync(
                    package,
                    existingRemoteBeforeUpload,
                    cancellationToken);
                if (!verification.IsValid)
                {
                    throw new VaultMediaException(
                        MediaFailureState.Corrupted,
                        "The OneDrive object exists but conflicts with the package.");
                }

                await WriteManifestAsync(
                    package,
                    new OneDriveBlobManifest(
                        package,
                        EncryptedBlobState.Pending,
                        existingRemoteBeforeUpload.Id,
                        existingRemoteBeforeUpload.ETag,
                        null),
                    cancellationToken);
                return CreateReceipt(
                    package,
                    existingRemoteBeforeUpload,
                    EncryptedBlobState.Pending);
            }

            var name = GetOpaqueName(package);
            using var sessionRequest = new HttpRequestMessage(
                HttpMethod.Post,
                $"{GraphBase}/me/drive/special/approot:/{Uri.EscapeDataString(name)}:/createUploadSession");
            var sessionBodyJson = JsonSerializer.Serialize(
                new
                {
                    item = new Dictionary<string, string>
                    {
                        ["name"] = name,
                        ["@microsoft.graph.conflictBehavior"] = "fail"
                    }
                });
            sessionRequest.Content = new StringContent(
                sessionBodyJson,
                Encoding.UTF8,
                "application/json");

            using var sessionResponse = await _httpClient.SendAsync(
                sessionRequest,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);
            if (!sessionResponse.IsSuccessStatusCode)
            {
                throw await CreateGraphExceptionAsync(
                    "OneDrive resumable upload session could not be created.",
                    sessionResponse,
                    cancellationToken);
            }

            await using var sessionBody = await sessionResponse.Content.ReadAsStreamAsync(
                cancellationToken);
            using var sessionJson = await JsonDocument.ParseAsync(
                sessionBody,
                cancellationToken: cancellationToken);
            if (!sessionJson.RootElement.TryGetProperty("uploadUrl", out var uploadUrlElement) ||
                !Uri.TryCreate(uploadUrlElement.GetString(), UriKind.Absolute, out var uploadUri))
            {
                throw new VaultUnavailableException(
                    "OneDrive did not return a valid resumable upload URL.");
            }

            await UploadChunksAsync(
                uploadUri,
                bytes,
                cancellationToken);

            var remote = await GetRemoteMetadataAsync(
                package,
                cancellationToken);
            if (remote is null)
            {
                throw new VaultUnavailableException(
                    "OneDrive could not confirm the uploaded encrypted object.");
            }

            await WriteManifestAsync(
                package,
                new OneDriveBlobManifest(
                    package,
                    EncryptedBlobState.Pending,
                    remote.Id,
                    remote.ETag,
                    null),
                cancellationToken);
            return CreateReceipt(
                package,
                remote,
                EncryptedBlobState.Pending);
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
            manifest.State != EncryptedBlobState.Committed ||
            string.IsNullOrWhiteSpace(manifest.RemoteId))
        {
            throw new VaultUnavailableException(
                "The OneDrive encrypted object is not committed.");
        }

        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            $"{GraphBase}/me/drive/items/{Uri.EscapeDataString(manifest.RemoteId)}/content");
        using var response = await _httpClient.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw await CreateGraphExceptionAsync(
                "The committed OneDrive ciphertext could not be downloaded.",
                response,
                cancellationToken);
        }

        var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        try
        {
            if (offset < 0 ||
                length <= 0 ||
                offset > bytes.LongLength ||
                length > bytes.LongLength - offset)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(length),
                    "The requested ciphertext range is outside the OneDrive object.");
            }

            var slice = GC.AllocateUninitializedArray<byte>((int)length);
            bytes.AsSpan((int)offset, (int)length).CopyTo(slice);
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
                "The OneDrive package manifest is missing.");
        }

        var remote = await GetRemoteMetadataAsync(
            package,
            cancellationToken);
        if (remote is null)
        {
            return new EncryptedBlobVerificationResult(
                false,
                manifest.State,
                "The OneDrive remote object is missing.");
        }

        return await VerifyPackageAsync(
            package,
            remote,
            cancellationToken);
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
                "A committed OneDrive object cannot be deleted as pending.");
        }

        if (!string.IsNullOrWhiteSpace(manifest.RemoteId))
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Delete,
                $"{GraphBase}/me/drive/items/{Uri.EscapeDataString(manifest.RemoteId)}");
            using var response = await _httpClient.SendAsync(
                request,
                cancellationToken);
            if (!response.IsSuccessStatusCode &&
                response.StatusCode != HttpStatusCode.NotFound)
            {
                throw await CreateGraphExceptionAsync(
                    "The pending OneDrive ciphertext could not be deleted.",
                    response,
                    cancellationToken);
            }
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
                "The OneDrive encrypted package has not been prepared.");
        }

        if (manifest.Package.ContentHash != package.ContentHash ||
            manifest.Package.Length != package.Length ||
            manifest.Package.EncryptionEpoch != package.EncryptionEpoch)
        {
            throw new VaultMediaException(
                MediaFailureState.Corrupted,
                "The OneDrive commit package conflicts with pending state.");
        }

        var remote = await GetRemoteMetadataAsync(
            package,
            cancellationToken);
        if (remote is null)
        {
            throw new VaultUnavailableException(
                "The pending OneDrive ciphertext disappeared.");
        }

        var verification = await VerifyPackageAsync(
            package,
            remote,
            cancellationToken);
        if (!verification.IsValid)
        {
            throw new VaultCorruptedException(
                "The pending OneDrive ciphertext cannot be committed.");
        }

        await WriteManifestAsync(
            package,
            new OneDriveBlobManifest(
                package,
                EncryptedBlobState.Committed,
                remote.Id,
                remote.ETag,
                manifest.UploadUrl),
            cancellationToken);
        return CreateReceipt(package, remote, EncryptedBlobState.Committed);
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
                        "The OneDrive ciphertext ended before the package length.");
                }

                hash.AppendData(bytes, offset, read);
                offset += read;
            }

            var extra = new byte[1];
            if (await ciphertext.ReadAsync(extra, cancellationToken) != 0)
            {
                throw new VaultMediaException(
                    MediaFailureState.ObjectSizeLimitExceeded,
                    "The OneDrive ciphertext exceeds the package length.");
            }

            var actual = Convert.ToHexStringLower(hash.GetHashAndReset());
            if (!CryptographicOperations.FixedTimeEquals(
                    Encoding.ASCII.GetBytes(actual),
                    Encoding.ASCII.GetBytes(package.ContentHash)))
            {
                throw new VaultMediaException(
                    MediaFailureState.Corrupted,
                    "The OneDrive ciphertext hash differs from the package.");
            }

            return bytes;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(bytes);
            throw;
        }
    }

    private async Task UploadChunksAsync(
        Uri uploadUri,
        byte[] ciphertext,
        CancellationToken cancellationToken)
    {
        const int chunkSize = 1024 * 1024;
        var offset = 0;
        while (offset < ciphertext.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var length = Math.Min(chunkSize, ciphertext.Length - offset);
            var end = offset + length - 1;
            using var request = new HttpRequestMessage(
                HttpMethod.Put,
                uploadUri);
            request.Content = new ByteArrayContent(
                ciphertext.AsSpan(offset, length).ToArray());
            request.Content.Headers.ContentLength = length;
            request.Content.Headers.ContentRange =
                new ContentRangeHeaderValue(offset, end, ciphertext.Length);

            using var response = await _httpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);
            if (response.StatusCode is not (
                HttpStatusCode.Accepted or
                HttpStatusCode.OK or
                HttpStatusCode.Created))
            {
                throw await CreateGraphExceptionAsync(
                    "OneDrive resumable upload chunk failed.",
                    response,
                    cancellationToken);
            }

            offset += length;
        }
    }

    private async Task<RemoteObject?> GetRemoteMetadataAsync(
        EncryptedObjectPackage package,
        CancellationToken cancellationToken)
    {
        var name = GetOpaqueName(package);
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            $"{GraphBase}/me/drive/special/approot:/{Uri.EscapeDataString(name)}");
        request.Headers.Accept.Add(
            new MediaTypeWithQualityHeaderValue("application/json"));
        using var response = await _httpClient.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        if (!response.IsSuccessStatusCode)
        {
            throw await CreateGraphExceptionAsync(
                "OneDrive encrypted object metadata could not be read.",
                response,
                cancellationToken);
        }

        await using var body = await response.Content.ReadAsStreamAsync(
            cancellationToken);
        using var json = await JsonDocument.ParseAsync(
            body,
            cancellationToken: cancellationToken);
        var root = json.RootElement;
        return new RemoteObject(
            root.GetProperty("id").GetString()!,
            root.TryGetProperty("eTag", out var eTag)
                ? eTag.GetString()
                : null,
            root.TryGetProperty("cTag", out var cTag)
                ? cTag.GetString()
                : null,
            root.TryGetProperty("size", out var size)
                ? size.GetInt64()
                : null);
    }

    private async Task<EncryptedBlobVerificationResult> VerifyPackageAsync(
        EncryptedObjectPackage package,
        RemoteObject remote,
        CancellationToken cancellationToken)
    {
        if (!remote.Size.HasValue ||
            remote.Size.Value != package.Length)
        {
            return new EncryptedBlobVerificationResult(
                false,
                EncryptedBlobState.Pending,
                "The OneDrive ciphertext size differs from the package.");
        }

        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            $"{GraphBase}/me/drive/items/{Uri.EscapeDataString(remote.Id)}/content");
        using var response = await _httpClient.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return new EncryptedBlobVerificationResult(
                false,
                EncryptedBlobState.Pending,
                "The OneDrive ciphertext could not be downloaded.");
        }

        var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        try
        {
            var actual = Convert.ToHexStringLower(SHA256.HashData(bytes));
            var valid = CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(actual),
                Encoding.ASCII.GetBytes(package.ContentHash));
            var manifest = await ReadManifestAsync(package, cancellationToken);
            return new EncryptedBlobVerificationResult(
                valid,
                manifest?.State ?? EncryptedBlobState.Pending,
                valid
                    ? null
                    : "The OneDrive ciphertext hash differs from the package.");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    private static EncryptedBlobReceipt CreateReceipt(
        EncryptedObjectPackage package,
        RemoteObject remote,
        EncryptedBlobState state) =>
        new(
            package.ObjectId,
            package.Generation,
            remote.Id,
            remote.ETag ?? package.ContentHash,
            state);

    private static string GetOpaqueName(EncryptedObjectPackage package) =>
        $"atlasum-{package.ObjectId:N}-g{package.Generation}.enc";

    private string GetManifestPath(Guid objectId, ulong generation) =>
        Path.Combine(
            _manifestRoot,
            objectId.ToString("N"),
            $"{generation}.json");

    private async Task<OneDriveBlobManifest?> ReadManifestAsync(
        EncryptedObjectPackage package,
        CancellationToken cancellationToken) =>
        await ReadManifestByIdAsync(
            package.ObjectId,
            package.Generation,
            cancellationToken);

    private async Task<OneDriveBlobManifest?> ReadManifestByIdAsync(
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
        return await JsonSerializer.DeserializeAsync<OneDriveBlobManifest>(
            stream,
            cancellationToken: cancellationToken);
    }

    private async Task WriteManifestAsync(
        EncryptedObjectPackage package,
        OneDriveBlobManifest manifest,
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

    private static async Task<Exception> CreateGraphExceptionAsync(
        string message,
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        return new VaultUnavailableException(
            $"{message} HTTP {(int)response.StatusCode}: " +
            (string.IsNullOrWhiteSpace(body) ? response.ReasonPhrase : "Graph response redacted."));
    }

    private sealed record RemoteObject(
        string Id,
        string? ETag,
        string? CTag,
        long? Size);

    private sealed record OneDriveBlobManifest(
        EncryptedObjectPackage Package,
        EncryptedBlobState State,
        string? RemoteId,
        string? ETag,
        string? UploadUrl);
}
