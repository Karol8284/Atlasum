using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Atlasum.Core.GoogleDrive;
using Atlasum.Vault;
using Google.Apis.Drive.v3;
using Google.Apis.Upload;

namespace Atlasum.Infrastructure.GoogleDrive;

/// <summary>
/// Stores only ciphertext in appDataFolder through the Google Drive drive.file scope.
/// </summary>
public sealed class GoogleDriveEncryptedBlobStore : IEncryptedBlobStore
{
    private readonly GoogleDriveProvider _provider;
    private readonly string _manifestRoot;

    /// <summary>
    /// Creates a provider-neutral Drive adapter with a local pending/committed manifest.
    /// </summary>
    public GoogleDriveEncryptedBlobStore(
        GoogleDriveProvider provider,
        string manifestRoot)
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        ArgumentException.ThrowIfNullOrWhiteSpace(manifestRoot);
        _manifestRoot = Path.GetFullPath(manifestRoot);
        Directory.CreateDirectory(_manifestRoot);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                _manifestRoot,
                UnixFileMode.UserRead |
                UnixFileMode.UserWrite |
                UnixFileMode.UserExecute);
        }
    }

    /// <inheritdoc />
    public async Task<EncryptedBlobReceipt> PutAsync(
        EncryptedObjectPackage package,
        Stream ciphertext,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(package);
        ArgumentNullException.ThrowIfNull(ciphertext);
        if (!ciphertext.CanRead)
        {
            throw new VaultUnavailableException("The ciphertext source is not readable.");
        }

        var bytes = await ReadCiphertextAsync(
            ciphertext,
            package,
            cancellationToken);
        var manifest = await ReadManifestAsync(package, cancellationToken);
        var existing = await FindObjectAsync(package, cancellationToken);
        if (manifest is not null &&
            manifest.State == EncryptedBlobState.Committed &&
            existing is not null)
        {
            var verification = await VerifyLocalAndRemoteAsync(
                package,
                existing,
                cancellationToken);
            if (!verification.IsValid)
            {
                throw new VaultCorruptedException(
                    "The replayed Google encrypted object failed verification.");
            }

            return CreateReceipt(package, existing, EncryptedBlobState.Committed);
        }

        if (existing is not null)
        {
            var verification = await VerifyLocalAndRemoteAsync(
                package,
                existing,
                cancellationToken);
            if (!verification.IsValid)
            {
                throw new VaultMediaException(
                    MediaFailureState.Corrupted,
                    "The pending Google object conflicts with the package.");
            }

            await WriteManifestAsync(
                package,
                new GoogleDriveBlobManifest(package, EncryptedBlobState.Pending, existing.Id),
                cancellationToken);
            return CreateReceipt(package, existing, EncryptedBlobState.Pending);
        }

        var drive = _provider.GetEncryptedBlobDrive();
        var opaqueName = $"atlasum-{package.ObjectId:N}-g{package.Generation}.enc";
        var metadata = new Google.Apis.Drive.v3.Data.File
        {
            Name = opaqueName,
            MimeType = "application/octet-stream",
            Parents = ["appDataFolder"],
            AppProperties = new Dictionary<string, string>
            {
                ["atlasum_object_id"] = package.ObjectId.ToString("D"),
                ["atlasum_generation"] = package.Generation.ToString(),
                ["atlasum_sha256"] = package.ContentHash,
                ["atlasum_epoch"] = package.EncryptionEpoch.ToString()
            }
        };
        using var uploadStream = new MemoryStream(bytes, writable: false);
        var upload = drive.Files.Create(
            metadata,
            uploadStream,
            "application/octet-stream");
        upload.Fields =
            "id,name,size,md5Checksum,etag,version,appProperties";
        var progress = await upload.UploadAsync(cancellationToken);
        if (progress.Status != UploadStatus.Completed ||
            upload.ResponseBody is null ||
            string.IsNullOrWhiteSpace(upload.ResponseBody.Id))
        {
            throw new GoogleDriveException(
                "Google encrypted object upload did not complete.",
                progress.Exception);
        }

        await WriteManifestAsync(
            package,
            new GoogleDriveBlobManifest(
                package,
                EncryptedBlobState.Pending,
                upload.ResponseBody.Id),
            cancellationToken);
        return CreateReceipt(
            package,
            upload.ResponseBody,
            EncryptedBlobState.Pending);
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
            string.IsNullOrWhiteSpace(manifest.RemoteFileId))
        {
            throw new VaultUnavailableException(
                "The Google encrypted object is not committed.");
        }

        var bytes = await DownloadAsync(
            manifest.RemoteFileId!,
            cancellationToken);
        if (offset < 0 ||
            length <= 0 ||
            offset > bytes.LongLength ||
            length > bytes.LongLength - offset)
        {
            CryptographicOperations.ZeroMemory(bytes);
            throw new ArgumentOutOfRangeException(
                nameof(length),
                "The requested ciphertext range is outside the committed object.");
        }

        var slice = GC.AllocateUninitializedArray<byte>((int)length);
        bytes.AsSpan((int)offset, (int)length).CopyTo(slice);
        CryptographicOperations.ZeroMemory(bytes);
        return new MemoryStream(slice, writable: false);
    }

    /// <inheritdoc />
    public async Task<EncryptedBlobVerificationResult> VerifyAsync(
        EncryptedObjectPackage package,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(package);
        var manifest = await ReadManifestAsync(package, cancellationToken);
        if (manifest is null ||
            string.IsNullOrWhiteSpace(manifest.RemoteFileId))
        {
            return new EncryptedBlobVerificationResult(
                false,
                EncryptedBlobState.Pending,
                "The Google package manifest is missing.");
        }

        var file = await FindObjectByIdAsync(
            manifest.RemoteFileId,
            cancellationToken);
        if (file is null)
        {
            return new EncryptedBlobVerificationResult(
                false,
                manifest.State,
                "The Google remote object is missing.");
        }

        return await VerifyLocalAndRemoteAsync(
            package,
            file,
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
                "A committed Google encrypted object cannot be deleted as pending.");
        }

        if (!string.IsNullOrWhiteSpace(manifest.RemoteFileId))
        {
            var drive = _provider.GetEncryptedBlobDrive();
            await drive.Files.Delete(manifest.RemoteFileId)
                .ExecuteAsync(cancellationToken);
        }

        var manifestPath = GetManifestPath(objectId, generation);
        File.Delete(manifestPath);
    }

    /// <inheritdoc />
    public async Task<EncryptedBlobReceipt> CommitAsync(
        EncryptedObjectPackage package,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(package);
        var manifest = await ReadManifestAsync(package, cancellationToken);
        if (manifest is null ||
            string.IsNullOrWhiteSpace(manifest.RemoteFileId))
        {
            throw new VaultUnavailableException(
                "The Google encrypted package has not been prepared.");
        }

        if (manifest.Package.ContentHash != package.ContentHash ||
            manifest.Package.Length != package.Length ||
            manifest.Package.EncryptionEpoch != package.EncryptionEpoch)
        {
            throw new VaultMediaException(
                MediaFailureState.Corrupted,
                "The Google commit package conflicts with the pending package.");
        }

        var file = await FindObjectByIdAsync(
            manifest.RemoteFileId,
            cancellationToken);
        if (file is null)
        {
            throw new VaultUnavailableException(
                "The pending Google encrypted object disappeared.");
        }

        var verification = await VerifyLocalAndRemoteAsync(
            package,
            file,
            cancellationToken);
        if (!verification.IsValid)
        {
            throw new VaultCorruptedException(
                "The pending Google encrypted object cannot be committed.");
        }

        await WriteManifestAsync(
            package,
            new GoogleDriveBlobManifest(
                package,
                EncryptedBlobState.Committed,
                manifest.RemoteFileId),
            cancellationToken);
        return CreateReceipt(
            package,
            file,
            EncryptedBlobState.Committed);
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
                        "The ciphertext ended before the package length.");
                }

                hash.AppendData(bytes, offset, read);
                offset += read;
            }

            var extra = new byte[1];
            if (await ciphertext.ReadAsync(extra, cancellationToken) != 0)
            {
                throw new VaultMediaException(
                    MediaFailureState.ObjectSizeLimitExceeded,
                    "The ciphertext exceeds the package length.");
            }

            var actualHash = Convert.ToHexStringLower(hash.GetHashAndReset());
            if (!CryptographicOperations.FixedTimeEquals(
                    Encoding.ASCII.GetBytes(actualHash),
                    Encoding.ASCII.GetBytes(package.ContentHash)))
            {
                throw new VaultMediaException(
                    MediaFailureState.Corrupted,
                    "The ciphertext hash differs from the package.");
            }

            return bytes;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(bytes);
            throw;
        }
    }

    private async Task<Google.Apis.Drive.v3.Data.File?> FindObjectAsync(
        EncryptedObjectPackage package,
        CancellationToken cancellationToken)
    {
        var drive = _provider.GetEncryptedBlobDrive();
        var opaqueName = $"atlasum-{package.ObjectId:N}-g{package.Generation}.enc";
        var request = drive.Files.List();
        request.Q =
            $"name='{opaqueName}' and trashed=false";
        request.Spaces = "appDataFolder";
        request.Fields =
            "files(id,name,size,md5Checksum,etag,version,appProperties)";
        var response = await request.ExecuteAsync(cancellationToken);
        var file = response.Files?.SingleOrDefault(item =>
            item.AppProperties is not null &&
            item.AppProperties.TryGetValue("atlasum_object_id", out var objectId) &&
            string.Equals(objectId, package.ObjectId.ToString("D"), StringComparison.OrdinalIgnoreCase) &&
            item.AppProperties.TryGetValue("atlasum_generation", out var generation) &&
            generation == package.Generation.ToString());
        return file;
    }

    private async Task<Google.Apis.Drive.v3.Data.File?> FindObjectByIdAsync(
        string fileId,
        CancellationToken cancellationToken)
    {
        var drive = _provider.GetEncryptedBlobDrive();
        var request = drive.Files.Get(fileId);
        request.Fields =
            "id,name,size,md5Checksum,etag,version,appProperties";
        try
        {
            return await request.ExecuteAsync(cancellationToken);
        }
        catch (Google.GoogleApiException exception)
            when (exception.HttpStatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    private async Task<byte[]> DownloadAsync(
        string fileId,
        CancellationToken cancellationToken)
    {
        var drive = _provider.GetEncryptedBlobDrive();
        var request = drive.Files.Get(fileId);
        using var result = new MemoryStream();
        await request.DownloadAsync(result, cancellationToken);
        return result.ToArray();
    }

    private async Task<EncryptedBlobVerificationResult> VerifyLocalAndRemoteAsync(
        EncryptedObjectPackage package,
        Google.Apis.Drive.v3.Data.File remote,
        CancellationToken cancellationToken)
    {
        if (!remote.Size.HasValue ||
            remote.Size.Value != package.Length)
        {
            return new EncryptedBlobVerificationResult(
                false,
                EncryptedBlobState.Pending,
                "The Google ciphertext size differs from the package.");
        }

        var bytes = await DownloadAsync(remote.Id!, cancellationToken);
        try
        {
            var actual = Convert.ToHexStringLower(
                SHA256.HashData(bytes));
            var valid = CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(actual),
                Encoding.ASCII.GetBytes(package.ContentHash));
            var manifest = await ReadManifestAsync(package, cancellationToken);
            return new EncryptedBlobVerificationResult(
                valid,
                manifest?.State ?? EncryptedBlobState.Pending,
                valid
                    ? null
                    : "The Google ciphertext hash differs from the package.");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    private static EncryptedBlobReceipt CreateReceipt(
        EncryptedObjectPackage package,
        Google.Apis.Drive.v3.Data.File file,
        EncryptedBlobState state) =>
        new(
            package.ObjectId,
            package.Generation,
            file.Id ?? $"{package.ObjectId:N}-g{package.Generation}",
            file.Md5Checksum is not null
                ? file.Md5Checksum
                : package.ContentHash,
            state);

    private string GetManifestPath(Guid objectId, ulong generation) =>
        Path.Combine(
            _manifestRoot,
            objectId.ToString("N"),
            $"{generation}.json");

    private async Task<GoogleDriveBlobManifest?> ReadManifestAsync(
        EncryptedObjectPackage package,
        CancellationToken cancellationToken) =>
        await ReadManifestByIdAsync(
            package.ObjectId,
            package.Generation,
            cancellationToken);

    private async Task<GoogleDriveBlobManifest?> ReadManifestByIdAsync(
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
        return await JsonSerializer.DeserializeAsync<GoogleDriveBlobManifest>(
            stream,
            cancellationToken: cancellationToken);
    }

    private async Task WriteManifestAsync(
        EncryptedObjectPackage package,
        GoogleDriveBlobManifest manifest,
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

    private sealed record GoogleDriveBlobManifest(
        EncryptedObjectPackage Package,
        EncryptedBlobState State,
        string? RemoteFileId);
}
