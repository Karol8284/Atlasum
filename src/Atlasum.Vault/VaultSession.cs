using System.Security.Cryptography;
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
        VaultPayloadCodec.ValidateName(entryName);
        if (!_document.Entries.TryGetValue(entryName, out var value))
        {
            throw new KeyNotFoundException($"The vault entry does not exist: {entryName}");
        }

        return value.ToArray();
    }

    /// <summary>
    /// Lists decrypted entry names and sizes without exposing storage paths.
    /// </summary>
    public IReadOnlyList<(string Name, long Length)> ListEntries()
    {
        EnsureOpen();
        return _document.Entries
            .OrderBy(entry => entry.Key, StringComparer.Ordinal)
            .Select(entry => (entry.Key, (long)entry.Value.Length))
            .ToArray();
    }

    /// <summary>
    /// Lists authenticated media metadata without exposing a physical storage path.
    /// </summary>
    public MediaManifest ListMedia()
    {
        EnsureOpen();
        return new MediaManifest(_document.MediaObjects);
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
        var currentBytes = ReadActiveFile();
        CryptographicOperations.ZeroMemory(currentBytes);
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
