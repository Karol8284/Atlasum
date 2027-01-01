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
                _operation.Release();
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
            _operation.Release();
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
            _operation.Release();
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
            _operation.Release();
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
            _operation.Release();
        }
    }

    /// <summary>
    /// Opens a bounded, verified slice of one media entry in the active Vault.
    /// </summary>
    internal Stream OpenMediaRead(Guid mediaObjectId, long offset, long length)
    {
        _operation.Wait();
        try
        {
            EnsureOpenUnsafe();
            var media = _session.ListMedia().Objects
                .SingleOrDefault(item => item.Id == mediaObjectId);
            if (media is null)
            {
                throw new KeyNotFoundException("The media object does not exist.");
            }

            if (media.Availability != MediaAvailability.AvailableLocal)
            {
                throw new VaultMediaException(
                    MediaFailureState.Unavailable,
                    "The media object is not available locally.");
            }

            var slice = _session.ReadMediaRange(media, offset, length);
            var stream = new ZeroingReadOnlyStream(slice);
            _streams.Add(stream);
            return stream;
        }
        finally
        {
            _operation.Release();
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
            _operation.Release();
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
            _operation.Release();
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
            _operation.Release();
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
            _operation.Release();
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
            _operation.Release();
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
            _operation.Release();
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
            _operation.Release();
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
            _operation.Release();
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
            _operation.Release();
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
            _operation.Release();
        }
    }

    /// <inheritdoc />
    public void Lock()
    {
        _operation.Wait();
        try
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
        finally
        {
            _operation.Release();
        }
    }

    /// <inheritdoc />
    public void Dispose() => Lock();

    private void EnsureOpenUnsafe()
    {
        if (_disposed || _session.Status != VaultStatus.Open)
        {
            throw new InvalidOperationException("The Vault preview session is locked.");
        }
    }
}
