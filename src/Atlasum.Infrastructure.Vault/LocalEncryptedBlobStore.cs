using System.Security.Cryptography;
using System.Text.Json;
using Atlasum.Vault;

namespace Atlasum.Infrastructure.Vault;

/// <summary>
/// First local test adapter for the provider-neutral encrypted blob contract.
/// </summary>
public sealed class LocalEncryptedBlobStore : IEncryptedBlobStore
{
    private readonly string _rootPath;
    private readonly string _pendingPath;
    private readonly string _committedPath;
    private readonly string _manifestPath;

    /// <summary>
    /// Creates an isolated local encrypted-object store.
    /// </summary>
    public LocalEncryptedBlobStore(string rootPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);
        _rootPath = Path.GetFullPath(rootPath);
        _pendingPath = Path.Combine(_rootPath, "pending");
        _committedPath = Path.Combine(_rootPath, "committed");
        _manifestPath = Path.Combine(_rootPath, "manifests");
        Directory.CreateDirectory(_rootPath);
        Directory.CreateDirectory(_pendingPath);
        Directory.CreateDirectory(_committedPath);
        Directory.CreateDirectory(_manifestPath);

        if (!OperatingSystem.IsWindows())
        {
            foreach (var directory in new[] { _rootPath, _pendingPath, _committedPath, _manifestPath })
            {
                File.SetUnixFileMode(
                    directory,
                    UnixFileMode.UserRead |
                    UnixFileMode.UserWrite |
                    UnixFileMode.UserExecute);
            }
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
            throw new VaultUnavailableException("The encrypted blob source is not readable.");
        }

        EnsureSafePackage(package);
        var objectDirectory = GetObjectDirectory(_pendingPath, package.ObjectId);
        Directory.CreateDirectory(objectDirectory);
        var dataPath = Path.Combine(objectDirectory, $"{package.Generation}.blob");
        var manifestPath = GetManifestPath(package.ObjectId, package.Generation);
        var existing = await ReadManifestAsync(manifestPath, cancellationToken);
        if (existing is not null)
        {
            if (existing.Package.ContentHash != package.ContentHash ||
                existing.Package.Length != package.Length ||
                existing.Package.Generation != package.Generation ||
                existing.State == EncryptedBlobState.Committed)
            {
                throw new VaultMediaException(
                    MediaFailureState.Corrupted,
                    "The encrypted object conflicts with an existing generation.");
            }

            var existingVerification = await VerifyLocalFileAsync(
                dataPath,
                package,
                cancellationToken);
            if (!existingVerification.IsValid)
            {
                throw new VaultCorruptedException(
                    "The pending encrypted object failed cryptographic verification.");
            }

            return CreateReceipt(package, existing.State);
        }

        var temporaryPath = Path.Combine(
            objectDirectory,
            $".{package.Generation}.{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var output = new FileStream(
                             temporaryPath,
                             FileMode.CreateNew,
                             FileAccess.ReadWrite,
                             FileShare.None,
                             bufferSize: 64 * 1024,
                             FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                if (!OperatingSystem.IsWindows())
                {
                    File.SetUnixFileMode(
                        temporaryPath,
                        UnixFileMode.UserRead |
                        UnixFileMode.UserWrite);
                }

                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = GC.AllocateUninitializedArray<byte>(1024 * 1024);
                long total = 0;
                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var read = await ciphertext.ReadAsync(
                        buffer.AsMemory(),
                        cancellationToken);
                    if (read == 0)
                    {
                        break;
                    }

                    total = checked(total + read);
                    if (total > package.Length)
                    {
                        throw new VaultMediaException(
                            MediaFailureState.ObjectSizeLimitExceeded,
                            "The encrypted ciphertext exceeds the package length.");
                    }

                    hash.AppendData(buffer, 0, read);
                    await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                }

                if (total != package.Length)
                {
                    throw new VaultMediaException(
                        MediaFailureState.Corrupted,
                        "The encrypted ciphertext length differs from the package.");
                }

                var actualHash = Convert.ToHexStringLower(hash.GetHashAndReset());
                if (!CryptographicOperations.FixedTimeEquals(
                        System.Text.Encoding.ASCII.GetBytes(actualHash),
                        System.Text.Encoding.ASCII.GetBytes(package.ContentHash)))
                {
                    throw new VaultMediaException(
                        MediaFailureState.Corrupted,
                        "The encrypted ciphertext hash differs from the package.");
                }

                await output.FlushAsync(cancellationToken);
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporaryPath, dataPath, overwrite: false);
            try
            {
                await WriteManifestAsync(
                    manifestPath,
                    new LocalBlobManifest(package, EncryptedBlobState.Pending),
                    cancellationToken);
            }
            catch
            {
                try
                {
                    File.Delete(dataPath);
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }

                throw;
            }

            return CreateReceipt(package, EncryptedBlobState.Pending);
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

    /// <inheritdoc />
    public async Task<Stream> GetRangeAsync(
        Guid objectId,
        ulong generation,
        long offset,
        long length,
        CancellationToken cancellationToken = default)
    {
        if (length <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(length));
        }

        var manifestPath = GetManifestPath(objectId, generation);
        var manifest = await ReadManifestAsync(manifestPath, cancellationToken);
        if (manifest is null ||
            manifest.State != EncryptedBlobState.Committed)
        {
            throw new VaultUnavailableException(
                "The encrypted object is not committed.");
        }

        var dataPath = GetCommittedDataPath(objectId, generation);
        await using var input = new FileStream(
            dataPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 64 * 1024,
            FileOptions.Asynchronous);
        if (offset < 0 ||
            offset > input.Length ||
            length > input.Length - offset)
        {
            throw new ArgumentOutOfRangeException(
                nameof(length),
                "The requested ciphertext range is outside the committed object.");
        }

        input.Seek(offset, SeekOrigin.Begin);
        var result = GC.AllocateUninitializedArray<byte>((int)length);
        var read = 0;
        while (read < length)
        {
            var current = await input.ReadAsync(
                result.AsMemory(read, (int)(length - read)),
                cancellationToken);
            if (current == 0)
            {
                CryptographicOperations.ZeroMemory(result);
                throw new VaultCorruptedException(
                    "The committed encrypted object is truncated.");
            }

            read += current;
        }

        return new MemoryStream(result, writable: false);
    }

    /// <inheritdoc />
    public async Task<EncryptedBlobVerificationResult> VerifyAsync(
        EncryptedObjectPackage package,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(package);
        var manifestPath = GetManifestPath(package.ObjectId, package.Generation);
        var manifest = await ReadManifestAsync(manifestPath, cancellationToken);
        if (manifest is null)
        {
            return new EncryptedBlobVerificationResult(
                false,
                EncryptedBlobState.Pending,
                "The local package manifest is missing.");
        }

        var dataPath = manifest.State == EncryptedBlobState.Committed
            ? GetCommittedDataPath(package.ObjectId, package.Generation)
            : GetPendingDataPath(package.ObjectId, package.Generation);
        return await VerifyLocalFileAsync(
            dataPath,
            package,
            cancellationToken);
    }

    /// <inheritdoc />
    public async Task DeletePendingAsync(
        Guid objectId,
        ulong generation,
        CancellationToken cancellationToken = default)
    {
        var manifestPath = GetManifestPath(objectId, generation);
        var manifest = await ReadManifestAsync(manifestPath, cancellationToken);
        if (manifest is null)
        {
            return;
        }

        if (manifest.State == EncryptedBlobState.Committed)
        {
            throw new InvalidOperationException(
                "A committed encrypted object cannot be deleted with DeletePendingAsync.");
        }

        var dataPath = GetPendingDataPath(objectId, generation);
        File.Delete(dataPath);
        File.Delete(manifestPath);
        var objectDirectory = GetObjectDirectory(_pendingPath, objectId);
        if (Directory.Exists(objectDirectory) &&
            !Directory.EnumerateFileSystemEntries(objectDirectory).Any())
        {
            Directory.Delete(objectDirectory);
        }
    }

    /// <inheritdoc />
    public async Task<EncryptedBlobReceipt> CommitAsync(
        EncryptedObjectPackage package,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(package);
        var manifestPath = GetManifestPath(package.ObjectId, package.Generation);
        var manifest = await ReadManifestAsync(manifestPath, cancellationToken);
        if (manifest is null)
        {
            throw new VaultUnavailableException(
                "The encrypted package has not been prepared.");
        }

        if (manifest.Package.ContentHash != package.ContentHash ||
            manifest.Package.Length != package.Length ||
            manifest.Package.EncryptionEpoch != package.EncryptionEpoch)
        {
            throw new VaultMediaException(
                MediaFailureState.Corrupted,
                "The commit package conflicts with the pending package.");
        }

        if (manifest.State == EncryptedBlobState.Committed)
        {
            var replay = await VerifyLocalFileAsync(
                GetCommittedDataPath(package.ObjectId, package.Generation),
                package,
                cancellationToken);
            if (!replay.IsValid)
            {
                throw new VaultCorruptedException(
                    "The committed encrypted object failed replay verification.");
            }

            return CreateReceipt(package, EncryptedBlobState.Committed);
        }

        var pendingPath = GetPendingDataPath(package.ObjectId, package.Generation);
        var committedPath = GetCommittedDataPath(package.ObjectId, package.Generation);
        var verification = await VerifyLocalFileAsync(
            pendingPath,
            package,
            cancellationToken);
        if (!verification.IsValid)
        {
            throw new VaultCorruptedException(
                "The pending encrypted object cannot be committed.");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(committedPath)!);
        cancellationToken.ThrowIfCancellationRequested();
        File.Move(pendingPath, committedPath, overwrite: false);
        try
        {
            await WriteManifestAsync(
                manifestPath,
                new LocalBlobManifest(package, EncryptedBlobState.Committed),
                cancellationToken);
        }
        catch
        {
            try
            {
                if (File.Exists(committedPath))
                {
                    File.Move(committedPath, pendingPath, overwrite: false);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }

            throw;
        }

        return CreateReceipt(package, EncryptedBlobState.Committed);
    }

    private static EncryptedBlobReceipt CreateReceipt(
        EncryptedObjectPackage package,
        EncryptedBlobState state) =>
        new(
            package.ObjectId,
            package.Generation,
            $"{package.ObjectId:N}-g{package.Generation}",
            package.ContentHash,
            state);

    private static string GetObjectDirectory(string root, Guid objectId) =>
        Path.Combine(root, objectId.ToString("N"));

    private string GetPendingDataPath(Guid objectId, ulong generation) =>
        Path.Combine(
            GetObjectDirectory(_pendingPath, objectId),
            $"{generation}.blob");

    private string GetCommittedDataPath(Guid objectId, ulong generation) =>
        Path.Combine(
            GetObjectDirectory(_committedPath, objectId),
            $"{generation}.blob");

    private string GetManifestPath(Guid objectId, ulong generation) =>
        Path.Combine(
            GetObjectDirectory(_manifestPath, objectId),
            $"{generation}.json");

    private async Task<LocalBlobManifest?> ReadManifestAsync(
        string manifestPath,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(manifestPath))
        {
            return null;
        }

        try
        {
            await using var stream = new FileStream(
                manifestPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 4096,
                FileOptions.Asynchronous);
            var options = new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = false
            };
            return await JsonSerializer.DeserializeAsync<LocalBlobManifest>(
                stream,
                options,
                cancellationToken);
        }
        catch (JsonException exception)
        {
            throw new VaultCorruptedException(
                "The local encrypted object manifest is invalid.",
                exception);
        }
        catch (IOException exception)
        {
            throw new VaultUnavailableException(
                "The local encrypted object manifest could not be read.",
                exception);
        }
    }

    private async Task WriteManifestAsync(
        string manifestPath,
        LocalBlobManifest manifest,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(manifestPath)!);
        var temporaryPath = manifestPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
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
            File.Move(temporaryPath, manifestPath, overwrite: true);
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

    private async Task<EncryptedBlobVerificationResult> VerifyLocalFileAsync(
        string dataPath,
        EncryptedObjectPackage package,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(dataPath))
        {
            return new EncryptedBlobVerificationResult(
                false,
                EncryptedBlobState.Pending,
                "The local ciphertext file is missing.");
        }

        try
        {
            await using var input = new FileStream(
                dataPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 64 * 1024,
                FileOptions.Asynchronous);
            if (input.Length != package.Length)
            {
                return new EncryptedBlobVerificationResult(
                    false,
                    EncryptedBlobState.Pending,
                    "The local ciphertext length differs from the package.");
            }

            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = GC.AllocateUninitializedArray<byte>(64 * 1024);
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var read = await input.ReadAsync(buffer, cancellationToken);
                if (read == 0)
                {
                    break;
                }

                hash.AppendData(buffer, 0, read);
            }

            var actual = Convert.ToHexStringLower(hash.GetHashAndReset());
            var valid = CryptographicOperations.FixedTimeEquals(
                System.Text.Encoding.ASCII.GetBytes(actual),
                System.Text.Encoding.ASCII.GetBytes(package.ContentHash));
            if (!valid)
            {
                return new EncryptedBlobVerificationResult(
                    false,
                    EncryptedBlobState.Pending,
                    "The local ciphertext hash differs from the package.");
            }

            var manifest = await ReadManifestAsync(
                GetManifestPath(package.ObjectId, package.Generation),
                cancellationToken);
            return new EncryptedBlobVerificationResult(
                valid,
                manifest?.State ?? EncryptedBlobState.Pending,
                null);
        }
        catch (IOException)
        {
            return new EncryptedBlobVerificationResult(
                false,
                EncryptedBlobState.Pending,
                "The local ciphertext file could not be read.");
        }
        catch (UnauthorizedAccessException)
        {
            return new EncryptedBlobVerificationResult(
                false,
                EncryptedBlobState.Pending,
                "The local ciphertext file is not accessible.");
        }
    }

    private static void EnsureSafePackage(EncryptedObjectPackage package)
    {
        if (package.ObjectId == Guid.Empty)
        {
            throw new ArgumentException("The package object ID is invalid.");
        }

        if (package.Generation == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(package));
        }
    }

    private sealed record LocalBlobManifest(
        EncryptedObjectPackage Package,
        EncryptedBlobState State);
}
