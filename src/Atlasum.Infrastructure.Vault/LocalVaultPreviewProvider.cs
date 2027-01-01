using Atlasum.Application.Vault;
using Atlasum.Vault;
using System.Security.Cryptography;

namespace Atlasum.Infrastructure.Vault;

/// <summary>
/// Owns an unlocked Vault session and exposes only bounded read-only preview operations.
/// </summary>
public sealed class LocalVaultPreviewProvider : IVaultPreviewProvider
{
    private readonly VaultSession _session;
    private readonly List<ZeroingReadOnlyStream> _streams = [];
    private readonly SemaphoreSlim _operation = new(1, 1);
    private bool _disposed;
    private int _validationPending;

    private LocalVaultPreviewProvider(VaultSession session)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
    }

    /// <summary>
    /// Explicitly unlocks a local Vault while keeping key material inside Atlasum.Vault.
    /// </summary>
    public static LocalVaultPreviewProvider Open(string vaultPath, ReadOnlyMemory<char> password)
    {
        var session = VaultStore.Open(vaultPath, password);
        return new LocalVaultPreviewProvider(session);
    }

    /// <summary>
    /// Opens a registered Vault only when its stable ID matches the catalog binding.
    /// </summary>
    public static LocalVaultPreviewProvider Open(
        string vaultPath,
        ReadOnlyMemory<char> password,
        Guid expectedVaultId)
    {
        var session = VaultStore.Open(vaultPath, password, expectedVaultId);
        return new LocalVaultPreviewProvider(session);
    }

    /// <inheritdoc />
    public bool IsOpen
    {
        get
        {
            _operation.Wait();
            try
            {
                return !_disposed && _session.Status == VaultStatus.Open;
            }
            finally
            {
                ReleaseOperation();
            }
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<VaultPreviewItem> List()
    {
        _operation.Wait();
        try
        {
            EnsureOpenUnsafe();
            return _session.ListEntries()
                .Select(entry => new VaultPreviewItem(entry.Name, entry.Length))
                .ToArray();
        }
        finally
        {
            ReleaseOperation();
        }
    }

    internal (IReadOnlyList<VaultPreviewItem> Entries, MediaManifest Media) GetPreviewSnapshot()
    {
        _operation.Wait();
        try
        {
            EnsureOpenUnsafe();
            var snapshot = _session.GetPreviewSnapshot();
            return (
                snapshot.Entries
                    .Select(entry => new VaultPreviewItem(entry.Name, entry.Length))
                    .ToArray(),
                snapshot.Media);
        }
        finally
        {
            ReleaseOperation();
        }
    }

    /// <summary>
    /// Returns validated preview content when available without waiting for an in-flight operation.
    /// A busy provider defers active-file validation until its operation is released.
    /// </summary>
    internal (IReadOnlyList<VaultPreviewItem> Entries, MediaManifest Media)? TryGetPreviewSnapshot()
    {
        Interlocked.Exchange(ref _validationPending, 1);
        if (!_operation.Wait(0))
        {
            return null;
        }

        try
        {
            Interlocked.Exchange(ref _validationPending, 0);
            EnsureOpenUnsafe();
            var snapshot = _session.GetPreviewSnapshot();
            return (
                snapshot.Entries
                    .Select(entry => new VaultPreviewItem(entry.Name, entry.Length))
                    .ToArray(),
                snapshot.Media);
        }
        finally
        {
            ReleaseOperation();
        }
    }

    /// <inheritdoc />
    public Stream OpenRead(string entryName)
    {
        _operation.Wait();
        try
        {
            EnsureOpenUnsafe();
            var stream = new ZeroingReadOnlyStream(_session.Read(entryName));
            _streams.Add(stream);
            return stream;
        }
        finally
        {
            ReleaseOperation();
        }
    }

    /// <summary>
    /// Lists authenticated media metadata while the Vault session remains open.
    /// </summary>
    internal IReadOnlyList<MediaObject> ListMedia()
    {
        _operation.Wait();
        try
        {
            EnsureOpenUnsafe();
            return _session.ListMedia().Objects;
        }
        finally
        {
            ReleaseOperation();
        }
    }

    /// <summary>
    /// Atomically imports one explicitly selected local media source.
    /// </summary>
    internal async Task<MediaObject> ImportMediaAsync(
        Stream source,
        long contentLength,
        CancellationToken cancellationToken)
    {
        await _operation.WaitAsync(cancellationToken);
        try
        {
            EnsureOpenUnsafe();
            return await _session.ImportMediaAsync(
                source,
                contentLength,
                cancellationToken: cancellationToken);
        }
        finally
        {
            ReleaseOperation();
        }
    }

    internal (MediaObject Media, MediaRangeResult Range, Stream? Stream)? TryOpenMediaPreview(
        Guid mediaObjectId,
        string rangeHeader)
    {
        _operation.Wait();
        try
        {
            EnsureOpenUnsafe();
            var media = _session.GetMediaInfo(mediaObjectId);
            if (media is null)
            {
                return null;
            }

            var range = MediaRangeParser.Parse(rangeHeader, media.Length);
            if (!range.IsValid || media.Availability != MediaAvailability.AvailableLocal)
            {
                return (media, range, null);
            }

            var slice = _session.TryReadMediaRange(
                mediaObjectId, range.Range?.Start ?? 0, range.Range?.Length ?? media.Length)!;
            var stream = new ZeroingReadOnlyStream(slice);
            _streams.Add(stream);
            return (media, range, stream);
        }
        finally
        {
            ReleaseOperation();
        }
    }

    /// <summary>
    /// Opens a bounded, verified slice of one media entry in the active Vault.
    /// </summary>
    internal Stream OpenMediaRead(Guid mediaObjectId, long offset, long length)
        => TryOpenMediaRead(mediaObjectId, offset, length)
            ?? throw new KeyNotFoundException("The media object does not exist.");

    internal Stream? TryOpenMediaRead(Guid mediaObjectId, long offset, long length)
    {
        _operation.Wait();
        try
        {
            EnsureOpenUnsafe();
            var slice = _session.TryReadMediaRange(mediaObjectId, offset, length);
            if (slice is null)
            {
                return null;
            }

            var stream = new ZeroingReadOnlyStream(slice);
            _streams.Add(stream);
            return stream;
        }
        finally
        {
            ReleaseOperation();
        }
    }

    internal bool ValidateActiveFile()
    {
        // An in-flight import owns the session and may need the host's UI context.
        // Defer catalog validation rather than blocking that context on its semaphore.
        Interlocked.Exchange(ref _validationPending, 1);
        if (!_operation.Wait(0))
        {
            return true;
        }
        try
        {
            Interlocked.Exchange(ref _validationPending, 0);
            if (_disposed)
            {
                return false;
            }

            EnsureOpenUnsafe();
            _session.ValidateActiveFile();
            return true;
        }
        catch (Exception exception) when (
            exception is VaultException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            LockUnsafe();
            throw;
        }
        finally
        {
            ReleaseOperation();
        }
    }

    /// <summary>
    /// Creates an encrypted backup while preserving the exclusive in-session verification state.
    /// </summary>
    internal string Backup(string outputPath)
    {
        _operation.Wait();
        try
        {
            EnsureOpenUnsafe();
            return _session.Backup(outputPath);
        }
        finally
        {
            ReleaseOperation();
        }
    }

    /// <summary>
    /// Reads the encrypted project backup manifest for this open session.
    /// </summary>
    internal ProjectBackupManifest ReadProjectManifest()
    {
        _operation.Wait();
        try
        {
            EnsureOpenUnsafe();
            return ProjectBackupService.ReadManifest(_session);
        }
        finally
        {
            ReleaseOperation();
        }
    }

    /// <summary>
    /// Saves or updates a folder mapping inside the encrypted project manifest.
    /// </summary>
    internal ulong SaveProjectMapping(ProjectBackupMapping mapping)
    {
        _operation.Wait();
        try
        {
            EnsureOpenUnsafe();
            return ProjectBackupService.SaveMapping(_session, mapping);
        }
        finally
        {
            ReleaseOperation();
        }
    }

    /// <summary>
    /// Removes a mapping configuration while retaining snapshot history.
    /// </summary>
    internal ulong RemoveProjectMapping(Guid mappingId)
    {
        _operation.Wait();
        try
        {
            EnsureOpenUnsafe();
            return ProjectBackupService.RemoveMapping(_session, mappingId);
        }
        finally
        {
            ReleaseOperation();
        }
    }

    /// <summary>
    /// Executes an incremental read-only snapshot for a mapped folder.
    /// </summary>
    internal ProjectSnapshotReport SnapshotProjectFolder(
        ProjectBackupMapping mapping,
        TimeProvider? timeProvider = null)
    {
        _operation.Wait();
        try
        {
            EnsureOpenUnsafe();
            return ProjectBackupService.SnapshotFolder(_session, mapping, timeProvider);
        }
        finally
        {
            ReleaseOperation();
        }
    }

    /// <summary>
    /// Explicitly resumes project history cleanup after a retention safety hold.
    /// </summary>
    internal ulong ResumeProjectRetention(Guid mappingId, TimeProvider? timeProvider = null)
    {
        _operation.Wait();
        try
        {
            EnsureOpenUnsafe();
            return ProjectBackupService.ResumeRetention(_session, mappingId, timeProvider);
        }
        finally
        {
            ReleaseOperation();
        }
    }

    /// <summary>
    /// Restores files under a logical prefix (or retained snapshot generation) with SHA-256 verification.
    /// </summary>
    internal ProjectRestoreReport RestoreProjectFolder(
        string targetVaultPrefix,
        string destinationDirectory,
        bool overwrite,
        ulong? snapshotGeneration)
    {
        _operation.Wait();
        try
        {
            EnsureOpenUnsafe();
            return ProjectBackupService.RestoreFolder(
                _session,
                targetVaultPrefix,
                destinationDirectory,
                overwrite,
                snapshotGeneration);
        }
        finally
        {
            ReleaseOperation();
        }
    }

    /// <summary>
    /// Opens a verified zeroing read-only stream for one project file in the active Vault.
    /// </summary>
    internal (ProjectFileRecord Record, Stream Stream) OpenProjectFileRead(Guid fileId)
    {
        _operation.Wait();
        try
        {
            EnsureOpenUnsafe();
            var (record, content) = ProjectBackupService.ReadProjectFile(_session, fileId);
            var stream = new ZeroingReadOnlyStream(content);
            _streams.Add(stream);
            return (record, stream);
        }
        finally
        {
            ReleaseOperation();
        }
    }

    /// <summary>
    /// Exports one verified project file outside the Vault.
    /// </summary>
    internal string ExportProjectFile(Guid fileId, string destinationDirectory, bool overwrite)
    {
        _operation.Wait();
        try
        {
            EnsureOpenUnsafe();
            return ProjectBackupService.ExportProjectFile(_session, fileId, destinationDirectory, overwrite);
        }
        finally
        {
            ReleaseOperation();
        }
    }

    /// <summary>
    /// Deletes one file from the current Vault index while preserving retained snapshot history.
    /// </summary>
    internal ulong DeleteProjectFile(Guid fileId)
    {
        _operation.Wait();
        try
        {
            EnsureOpenUnsafe();
            return ProjectBackupService.DeleteProjectFile(_session, fileId);
        }
        finally
        {
            ReleaseOperation();
        }
    }

    /// <inheritdoc />
    public void Lock()
    {
        _operation.Wait();
        try
        {
            LockUnsafe();
        }
        finally
        {
            ReleaseOperation();
        }
    }

    /// <inheritdoc />
    public void Dispose() => Lock();

    private void LockUnsafe()
    {
        if (_disposed)
        {
            return;
        }

        foreach (var stream in _streams)
        {
            stream.Dispose();
        }

        _streams.Clear();
        _session.Lock();
        _disposed = true;
    }

    private void ReleaseOperation()
    {
        _operation.Release();
        if (Volatile.Read(ref _validationPending) != 0 && !_disposed)
        {
            ValidateActiveFile();
        }
    }

    private void EnsureOpenUnsafe()
    {
        if (_disposed || _session.Status != VaultStatus.Open)
        {
            throw new InvalidOperationException("The Vault preview session is locked.");
        }
    }
}
