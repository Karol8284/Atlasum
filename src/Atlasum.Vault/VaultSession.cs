using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using Atlasum.Vault.Internal;

namespace Atlasum.Vault;

/// <summary>
/// Owns the exclusive lock and data key for an opened local vault.
/// </summary>
public sealed class VaultSession : IDisposable, IAsyncDisposable
{
    private readonly string _vaultPath;
    private readonly VaultFileLock _fileLock;
    private readonly VaultDocument _document;
    private byte[]? _dataKey;
    private byte[] _activeFileDigest;
    private VaultFile _file;
    private bool _disposed;
    internal IVaultCommitFault? CommitFault { get; set; }

    private VaultSession(
        string vaultPath,
        VaultFileLock fileLock,
        VaultFile file,
        VaultDocument document,
        byte[] dataKey,
        byte[] activeFileDigest)
    {
        _vaultPath = vaultPath;
        _fileLock = fileLock;
        _file = file;
        _document = document;
        _dataKey = dataKey;
        _activeFileDigest = activeFileDigest.ToArray();
    }

    /// <summary>
    /// Gets the current session state.
    /// </summary>
    public VaultStatus Status => _disposed ? VaultStatus.Locked : VaultStatus.Open;

    internal static VaultSession Create(
        string vaultPath,
        VaultFileLock fileLock,
        VaultFile file,
        VaultDocument document,
        byte[] dataKey,
        byte[] activeFileDigest) =>
        new(vaultPath, fileLock, file, document, dataKey, activeFileDigest);

    /// <summary>
    /// Reads one encrypted entry and returns a caller-owned copy.
    /// </summary>
    public byte[] Read(string entryName)
    {
        EnsureOpen();
        EnsureActiveFileUnchanged();
        VaultPayloadCodec.ValidateName(entryName);
        if (!_document.Entries.TryGetValue(entryName, out var value))
        {
            throw new KeyNotFoundException($"The vault entry does not exist: {entryName}");
        }

        return value.ToArray();
    }

    /// <summary>
    /// Reads a bounded set of entries with one full active-file validation at the
    /// beginning and end of the operation. Copies are zeroed after each callback.
    /// </summary>
    public void ReadBatch(
        IReadOnlyList<string> entryNames,
        Action<string, byte[]> consume)
    {
        ArgumentNullException.ThrowIfNull(entryNames);
        ArgumentNullException.ThrowIfNull(consume);
        EnsureOpen();
        EnsureActiveFileUnchanged();
        var stamp = GetActiveFileStamp();

        try
        {
            foreach (var entryName in entryNames)
            {
                EnsureOpen();
                VaultPayloadCodec.ValidateName(entryName);
                EnsureActiveFileStampUnchanged(stamp);
                if (!_document.Entries.TryGetValue(entryName, out var value))
                {
                    throw new KeyNotFoundException($"The vault entry does not exist: {entryName}");
                }

                var content = value.ToArray();
                try
                {
                    consume(entryName, content);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(content);
                }
            }
        }
        finally
        {
            EnsureActiveFileUnchanged();
        }
    }

    /// <summary>
    /// Lists decrypted entry names and sizes without exposing storage paths.
    /// </summary>
    public IReadOnlyList<(string Name, long Length)> ListEntries()
    {
        EnsureOpen();
        EnsureActiveFileUnchanged();
        return GetEntriesUnsafe();
    }

    /// <summary>
    /// Returns preview metadata with one active-file validation.
    /// </summary>
    public (IReadOnlyList<(string Name, long Length)> Entries, MediaManifest Media) GetPreviewSnapshot()
    {
        EnsureOpen();
        EnsureActiveFileUnchanged();
        return (GetEntriesUnsafe(), new MediaManifest(_document.MediaObjects));
    }

    private IReadOnlyList<(string Name, long Length)> GetEntriesUnsafe() =>
        _document.Entries
            .OrderBy(entry => entry.Key, StringComparer.Ordinal)
            .Select(entry => (entry.Key, (long)entry.Value.Length))
            .ToArray();

    /// <summary>
    /// Reads one verified range without copying the complete media entry.
    /// </summary>
    public byte[] ReadMediaRange(
        MediaObject media,
        long offset,
        long length)
    {
        EnsureOpen();
        EnsureActiveFileUnchanged();
        ArgumentNullException.ThrowIfNull(media);
        return ReadMediaRangeCore(media, offset, length);
    }

    /// <summary>
    /// Finds authenticated media metadata and reads a verified range with one active-file validation.
    /// Returns null when this session does not contain the requested media object.
    /// </summary>
    public byte[]? TryReadMediaRange(Guid mediaObjectId, long offset, long length)
    {
        EnsureOpen();
        var media = _document.MediaObjects.SingleOrDefault(item => item.Id == mediaObjectId);
        if (media is null)
        {
            return null;
        }

        EnsureActiveFileUnchanged();
        if (media.Availability != MediaAvailability.AvailableLocal)
        {
            throw new VaultMediaException(
                MediaFailureState.Unavailable,
                "The media object is not available locally.");
        }

        return ReadMediaRangeCore(media, offset, length);
    }

    /// <summary>
    /// Gets metadata from the authenticated session snapshot for range selection only.
    /// Reading content must still validate the active file through a range-read operation.
    /// </summary>
    public MediaObject? GetMediaInfo(Guid mediaObjectId)
    {
        EnsureOpen();
        return _document.MediaObjects.SingleOrDefault(item => item.Id == mediaObjectId);
    }

    private byte[] ReadMediaRangeCore(MediaObject media, long offset, long length)
    {
        VaultPayloadCodec.ValidateName(media.OpaquePath);
        if (!_document.Entries.TryGetValue(media.OpaquePath, out var content))
        {
            throw new VaultMediaException(
                MediaFailureState.Unavailable,
                "The media entry does not exist.");
        }

        if (content.LongLength != media.Length)
        {
            throw new VaultMediaException(
                MediaFailureState.Corrupted,
                "The media content length is inconsistent with its manifest.");
        }

        var actualHash = Convert.ToHexStringLower(
            SHA256.HashData(content));
        if (!CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(actualHash),
                Encoding.ASCII.GetBytes(media.ContentHash)))
        {
            throw new VaultMediaException(
                MediaFailureState.Corrupted,
                "The media content hash is inconsistent with its manifest.");
        }

        var signatureLength = (int)Math.Min(
            MediaLimits.Default.MaximumSignatureBytes,
            content.Length);
        var signature = MediaSignatureValidator.Validate(
            content.AsSpan(0, signatureLength),
            content.LongLength,
            media.MimeType);
        if (!signature.IsValid)
        {
            throw new VaultMediaException(
                signature.FailureState,
                "The media content signature is inconsistent with its manifest.");
        }

        if (offset < 0 ||
            length <= 0 ||
            offset > content.LongLength ||
            length > content.LongLength - offset)
        {
            throw new VaultMediaException(
                MediaFailureState.Corrupted,
                "The requested media range is invalid.");
        }

        var slice = GC.AllocateUninitializedArray<byte>((int)length);
        content.AsSpan((int)offset, (int)length).CopyTo(slice);
        return slice;
    }

    /// <summary>
    /// Lists authenticated media metadata without exposing a physical storage path.
    /// </summary>
    public MediaManifest ListMedia()
    {
        EnsureOpen();
        EnsureActiveFileUnchanged();
        return new MediaManifest(_document.MediaObjects);
    }

    /// <summary>
    /// Reads one bounded local source in chunks, validates it, and atomically publishes
    /// its content and manifest metadata as one Vault generation.
    /// </summary>
    public async Task<MediaObject> ImportMediaAsync(
        Stream source,
        long contentLength,
        MediaLimits? limits = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        EnsureOpen();
        limits ??= MediaLimits.Intake;

        if (!source.CanRead)
        {
            throw new VaultMediaException(
                MediaFailureState.Unavailable,
                "The selected media source is not readable.");
        }

        if (contentLength <= 0 || contentLength > limits.MaximumObjectBytes)
        {
            throw new VaultMediaException(
                MediaFailureState.ObjectSizeLimitExceeded,
                "The selected media exceeds the configured object size limit.");
        }

        if (contentLength > int.MaxValue)
        {
            throw new VaultMediaException(
                MediaFailureState.ObjectSizeLimitExceeded,
                "The selected media cannot be represented by the current Vault payload.");
        }

        var expectedChunks = (contentLength + limits.MaximumChunkBytes - 1) /
            limits.MaximumChunkBytes;
        if (expectedChunks > limits.MaximumChunkCount)
        {
            throw new VaultMediaException(
                MediaFailureState.ChunkCountLimitExceeded,
                "The selected media exceeds the configured chunk count.");
        }

        if (source.CanSeek && source.Length != contentLength)
        {
            throw new VaultMediaException(
                MediaFailureState.Corrupted,
                "The selected media length changed before intake.");
        }

        var contentBytes = GC.AllocateUninitializedArray<byte>((int)contentLength);
        var buffer = ArrayPool<byte>.Shared.Rent(limits.MaximumChunkBytes);
        var contentPublished = false;
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var offset = 0;
            while (offset < contentBytes.Length)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var requested = Math.Min(limits.MaximumChunkBytes, contentBytes.Length - offset);
                var read = await source.ReadAsync(
                    buffer.AsMemory(0, requested),
                    cancellationToken);
                if (read == 0)
                {
                    throw new VaultMediaException(
                        MediaFailureState.Corrupted,
                        "The selected media ended before its declared length.");
                }

                hash.AppendData(buffer, 0, read);
                buffer.AsSpan(0, read).CopyTo(contentBytes.AsSpan(offset, read));
                offset += read;
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (await source.ReadAsync(buffer.AsMemory(0, 1), cancellationToken) != 0)
            {
                throw new VaultMediaException(
                    MediaFailureState.Corrupted,
                    "The selected media exceeded its declared length.");
            }

            var signatureLength = (int)Math.Min(
                limits.MaximumSignatureBytes,
                contentBytes.Length);
            var validation = MediaSignatureValidator.Validate(
                contentBytes.AsSpan(0, signatureLength),
                contentBytes.LongLength,
                limits: limits);
            if (!validation.IsValid)
            {
                throw new VaultMediaException(
                    validation.FailureState,
                    "The selected file is not a supported, verified media object.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            var now = DateTimeOffset.UtcNow;
            var id = Guid.NewGuid();
            var media = new MediaObject(
                id,
                $"media-{id:N}",
                validation.DetectedType!.MimeType,
                contentBytes.LongLength,
                now,
                now,
                Convert.ToHexStringLower(hash.GetHashAndReset()),
                _file.DataEpoch);
            if (_document.Entries.TryAdd(media.OpaquePath, contentBytes))
            {
                _document.MediaObjects.Add(media);
            }
            else
            {
                throw new VaultCorruptedException(
                    "The generated media identifier collides with an existing Vault entry.");
            }

            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                await CommitOpenDocumentAsync(cancellationToken);
                contentPublished = true;
                return media;
            }
            catch
            {
                _document.Entries.Remove(media.OpaquePath);
                _document.MediaObjects.Remove(media);
                throw;
            }
        }
        catch (IOException)
        {
            throw new VaultMediaException(
                MediaFailureState.Unavailable,
                "The selected media could not be read.");
        }
        catch (UnauthorizedAccessException)
        {
            throw new VaultMediaException(
                MediaFailureState.Unavailable,
                "The selected media could not be read.");
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
            if (!contentPublished)
            {
                CryptographicOperations.ZeroMemory(contentBytes);
            }
        }
    }

    /// <summary>
    /// Atomically publishes one encrypted entry update.
    /// </summary>
    public void Write(string entryName, ReadOnlyMemory<byte> content)
    {
        EnsureOpen();
        VaultPayloadCodec.ValidateName(entryName);
        var contentBytes = content.ToArray();
        var previous = _document.Entries.TryGetValue(entryName, out var oldValue) ? oldValue : null;
        _document.Entries[entryName] = contentBytes;

        try
        {
            EnsureActiveFileUnchanged();
            var nextGeneration = checked(_file.Generation + 1);
            var bytes = VaultStore.Serialize(_file, _dataKey!, _document, nextGeneration);
            var nextFile = VaultBinaryCodec.Parse(bytes);
            var nextDigest = VaultCrypto.Sha256(bytes);
            VaultAtomicCommit.Replace(_vaultPath, bytes, CommitFault);
            _file = nextFile;
            _activeFileDigest = nextDigest;
            if (previous is not null)
            {
                CryptographicOperations.ZeroMemory(previous);
            }
        }
        catch
        {
            if (previous is null)
            {
                _document.Entries.Remove(entryName);
            }
            else
            {
                _document.Entries[entryName] = previous;
            }

            CryptographicOperations.ZeroMemory(contentBytes);
            throw;
        }
    }

    /// <summary>
    /// Atomically applies multiple entry upserts and removals in a single Vault generation.
    /// </summary>
    public ulong CommitBatch(
        IReadOnlyDictionary<string, byte[]> upserts,
        IReadOnlyCollection<string>? removals = null)
    {
        EnsureOpen();
        ArgumentNullException.ThrowIfNull(upserts);

        var previousValues = new Dictionary<string, byte[]?>(StringComparer.Ordinal);
        var stagedCopies = new Dictionary<string, byte[]>(StringComparer.Ordinal);

        foreach (var (name, content) in upserts)
        {
            VaultPayloadCodec.ValidateName(name);
            ArgumentNullException.ThrowIfNull(content);
            previousValues[name] = _document.Entries.TryGetValue(name, out var existing) ? existing : null;
            stagedCopies[name] = content.ToArray();
        }

        if (removals is not null)
        {
            foreach (var name in removals)
            {
                VaultPayloadCodec.ValidateName(name);
                if (!previousValues.ContainsKey(name))
                {
                    previousValues[name] = _document.Entries.TryGetValue(name, out var existing) ? existing : null;
                }
            }
        }

        foreach (var (name, copy) in stagedCopies)
        {
            _document.Entries[name] = copy;
        }

        if (removals is not null)
        {
            foreach (var name in removals)
            {
                if (!stagedCopies.ContainsKey(name))
                {
                    _document.Entries.Remove(name);
                }
            }
        }

        try
        {
            EnsureActiveFileUnchanged();
            var nextGeneration = checked(_file.Generation + 1);
            var bytes = VaultStore.Serialize(_file, _dataKey!, _document, nextGeneration);
            var nextFile = VaultBinaryCodec.Parse(bytes);
            var nextDigest = VaultCrypto.Sha256(bytes);
            VaultAtomicCommit.Replace(_vaultPath, bytes, CommitFault);
            _file = nextFile;
            _activeFileDigest = nextDigest;
            CryptographicOperations.ZeroMemory(bytes);

            foreach (var previous in previousValues.Values)
            {
                if (previous is not null)
                {
                    CryptographicOperations.ZeroMemory(previous);
                }
            }

            return nextGeneration;
        }
        catch
        {
            foreach (var (name, previous) in previousValues)
            {
                if (previous is null)
                {
                    _document.Entries.Remove(name);
                }
                else
                {
                    _document.Entries[name] = previous;
                }
            }

            foreach (var copy in stagedCopies.Values)
            {
                CryptographicOperations.ZeroMemory(copy);
            }

            throw;
        }
    }

    /// <summary>
    /// Gets the current authenticated Vault generation.
    /// </summary>
    public ulong CurrentGeneration
    {
        get
        {
            EnsureOpen();
            return _file.Generation;
        }
    }

    /// <summary>
    /// Checks whether an opaque entry exists in the currently unlocked Vault.
    /// </summary>
    public bool ContainsEntry(string entryName)
    {
        EnsureOpen();
        VaultPayloadCodec.ValidateName(entryName);
        return _document.Entries.ContainsKey(entryName);
    }

    /// <summary>
    /// Performs authenticated verification of both wrappers, catalog, manifest and payload.
    /// </summary>
    public VaultVerificationResult VerifyIntegrity()
    {
        EnsureOpen();
        try
        {
            EnsureActiveFileUnchanged();
            VaultStore.VerifyCatalog(_file, _dataKey!);
            var payload = VaultCrypto.Decrypt(
                _dataKey!,
                _file.PayloadNonce,
                _file.Payload,
                VaultBinaryCodec.BuildPayloadAssociatedData(_file.VaultId, _file.DataEpoch));
            VaultDocument? document = null;
            try
            {
                document = VaultPayloadCodec.Parse(payload);
                return VaultVerificationResult.Success(VaultVerificationLevel.Cryptographic);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(payload);
                if (document is not null)
                {
                    VaultPayloadCodec.Clear(document);
                }
            }
        }
        catch (Exception exception) when (
            exception is Org.BouncyCastle.Crypto.InvalidCipherTextException
            or VaultException)
        {
            return VaultVerificationResult.Failure(
                VaultVerificationLevel.Cryptographic,
                "Authenticated vault verification failed.");
        }
    }

    /// <summary>
    /// Creates a complete encrypted backup only after authenticated verification succeeds.
    /// </summary>
    public string Backup(string outputPath)
    {
        EnsureOpen();
        var verification = VerifyIntegrity();
        if (!verification.IsValid)
        {
            throw new VaultCorruptedException("The active vault cannot be backed up until integrity is verified.");
        }

        var fullOutputPath = VaultStore.GetFullPath(outputPath);
        if (string.Equals(Path.GetFullPath(_vaultPath), fullOutputPath, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("The backup and active vault paths must be different.", nameof(outputPath));
        }

        var bytes = ReadActiveFile();
        try
        {
            VaultAtomicCommit.PublishNew(fullOutputPath, bytes);
            var structuralVerification = VaultStore.Verify(fullOutputPath);
            if (!structuralVerification.IsValid)
            {
                File.Delete(fullOutputPath);
                throw new VaultCorruptedException("The created backup did not pass structural verification.");
            }

            return fullOutputPath;
        }
        catch (IOException exception)
        {
            throw new VaultUnavailableException("The encrypted backup could not be published.", exception);
        }
        catch (UnauthorizedAccessException exception)
        {
            throw new VaultUnavailableException("The backup destination is not accessible.", exception);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    /// <summary>
    /// Clears the in-process data-key reference and releases the exclusive lock.
    /// </summary>
    public void Lock()
    {
        if (_disposed)
        {
            return;
        }

        if (_dataKey is not null)
        {
            CryptographicOperations.ZeroMemory(_dataKey);
            _dataKey = null;
        }

        VaultPayloadCodec.Clear(_document);
        _fileLock.Dispose();
        _disposed = true;
    }

    /// <summary>
    /// Locks the session.
    /// </summary>
    public void Dispose() => Lock();

    /// <summary>
    /// Locks the session asynchronously.
    /// </summary>
    public ValueTask DisposeAsync()
    {
        Lock();
        return ValueTask.CompletedTask;
    }

    private void EnsureOpen()
    {
        ObjectDisposedException.ThrowIf(_disposed || _dataKey is null, this);
    }

    private void EnsureActiveFileUnchanged()
    {
        try
        {
            using var stream = File.OpenRead(_vaultPath);
            if (stream.Length > VaultBinaryCodec.MaximumFileLength)
            {
                throw new VaultCorruptedException("The active vault exceeds the supported V1 file size limit.");
            }

            if (!CryptographicOperations.FixedTimeEquals(
                    SHA256.HashData(stream), _activeFileDigest))
            {
                throw new VaultCorruptedException("The active vault file changed after it was opened.");
            }
        }
        catch (IOException exception)
        {
            throw new VaultUnavailableException("The active vault file could not be reread.", exception);
        }
        catch (UnauthorizedAccessException exception)
        {
            throw new VaultUnavailableException("The active vault file is not accessible.", exception);
        }
    }

    private (long Length, long LastWriteTicks) GetActiveFileStamp()
    {
        var info = new FileInfo(_vaultPath);
        return (info.Length, info.LastWriteTimeUtc.Ticks);
    }

    private void EnsureActiveFileStampUnchanged(
        (long Length, long LastWriteTicks) expected)
    {
        var current = GetActiveFileStamp();
        if (current.Length != expected.Length ||
            current.LastWriteTicks != expected.LastWriteTicks)
        {
            throw new VaultCorruptedException(
                "The active vault file changed during the batch read.");
        }
    }

    /// <summary>
    /// Validates that the active file still matches this session without returning decrypted data.
    /// </summary>
    public void ValidateActiveFile()
    {
        EnsureOpen();
        EnsureActiveFileUnchanged();
    }

    private async Task CommitOpenDocumentAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureActiveFileUnchanged();
        var nextGeneration = checked(_file.Generation + 1);
        var bytes = VaultStore.Serialize(_file, _dataKey!, _document, nextGeneration);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var nextFile = VaultBinaryCodec.Parse(bytes);
            var nextDigest = VaultCrypto.Sha256(bytes);
            cancellationToken.ThrowIfCancellationRequested();
            await VaultAtomicCommit.ReplaceAsync(
                _vaultPath,
                bytes,
                CommitFault,
                cancellationToken);
            _file = nextFile;
            _activeFileDigest = nextDigest;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    private byte[] ReadActiveFile()
    {
        try
        {
            var fileInfo = new FileInfo(_vaultPath);
            if (fileInfo.Length > VaultBinaryCodec.MaximumFileLength)
            {
                throw new VaultCorruptedException("The active vault exceeds the supported V1 file size limit.");
            }

            var currentBytes = File.ReadAllBytes(_vaultPath);
            try
            {
                if (!CryptographicOperations.FixedTimeEquals(
                        VaultCrypto.Sha256(currentBytes),
                        _activeFileDigest))
                {
                    throw new VaultCorruptedException("The active vault file changed after it was opened.");
                }

                return currentBytes;
            }
            catch
            {
                CryptographicOperations.ZeroMemory(currentBytes);
                throw;
            }
        }
        catch (IOException exception)
        {
            throw new VaultUnavailableException("The active vault file could not be reread.", exception);
        }
        catch (UnauthorizedAccessException exception)
        {
            throw new VaultUnavailableException("The active vault file is not accessible.", exception);
        }
    }
}
