using System.Collections.Concurrent;
using System.Security.AccessControl;
using System.Security.Principal;
using Atlasum.Application.Vault;
using Atlasum.Vault;

namespace Atlasum.Infrastructure.Vault;

/// <summary>
/// Manages local Vault files and browser-owned preview sessions for a Web host.
/// </summary>
public sealed class LocalVaultCatalogService : IDisposable, IVaultHostCapability
{
    public static readonly TimeSpan DefaultSessionLifetime = TimeSpan.FromMinutes(15);

    private readonly string _vaultDirectory;
    private readonly string _backupDirectory;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _sessionLifetime;
    private readonly ConcurrentDictionary<string, OpenSession> _sessions = new();
    private readonly Timer _cleanupTimer;
    private readonly object _sync = new();

    /// <summary>
    /// Creates the local Vault catalog owned by one Web host process.
    /// </summary>
    public LocalVaultCatalogService(
        string? vaultDirectory = null,
        TimeProvider? timeProvider = null,
        TimeSpan? sessionLifetime = null)
    {
        _vaultDirectory = Path.GetFullPath(
            vaultDirectory ?? GetDefaultVaultDirectory());
        _backupDirectory = Path.Combine(_vaultDirectory, "Backups");
        _timeProvider = timeProvider ?? TimeProvider.System;
        _sessionLifetime = sessionLifetime ?? DefaultSessionLifetime;
        CreatePrivateDirectory(_vaultDirectory);
        CreatePrivateDirectory(_backupDirectory);
        _cleanupTimer = new Timer(
            _ => CleanupExpiredSessions(),
            null,
            TimeSpan.FromMinutes(1),
            TimeSpan.FromMinutes(1));
    }

    /// <inheritdoc />
    public bool CanManageLocalVaults => true;

    /// <summary>
    /// Lists local Vault files without opening them.
    /// </summary>
    public IReadOnlyList<LocalVaultSummary> List()
    {
        return Directory.EnumerateFiles(_vaultDirectory, "*.vault", SearchOption.TopDirectoryOnly)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .Select(path => new LocalVaultSummary(
                Path.GetFileNameWithoutExtension(path),
                VaultStore.GetStatus(path),
                new FileInfo(path).Length,
                VaultStore.Verify(path)))
            .ToArray();
    }

    /// <summary>
    /// Creates one new local Vault and returns the one-time recovery token.
    /// </summary>
    public VaultCreationResult Create(string name, ReadOnlyMemory<char> password)
    {
        var path = ResolveVaultPath(name);
        return VaultStore.Create(path, password);
    }

    /// <summary>
    /// Opens one Vault for a browser-owned session ID and invalidates any prior session.
    /// </summary>
    public LocalVaultOpenResult Open(
        string sessionId,
        string name,
        ReadOnlyMemory<char> password)
    {
        lock (_sync)
        {
            ValidateSessionId(sessionId);
            var path = ResolveVaultPath(name);
            LockUnsafe(sessionId);
            var provider = LocalVaultPreviewProvider.Open(path, password);
            var now = _timeProvider.GetUtcNow();
            var session = new OpenSession(
                path,
                name,
                provider,
                now,
                now);
            if (!_sessions.TryAdd(sessionId, session))
            {
                provider.Dispose();
                throw new InvalidOperationException("A Vault session is already active for this browser.");
            }

            RefreshAutoBackupEnginesUnsafe(sessionId, session);
            return new LocalVaultOpenResult(
                name,
                session.OpenedAtUtc,
                session.LastUsedAtUtc,
                provider.List(),
                provider.ListMedia());
        }
    }

    /// <summary>
    /// Gets one browser-owned open session or null after cleanup.
    /// </summary>
    public LocalVaultOpenResult? GetOpenSession(string sessionId)
    {
        lock (_sync)
        {
            CleanupExpiredSessionsUnsafe();
            if (!_sessions.TryGetValue(sessionId, out var session))
            {
                return null;
            }

            session.LastUsedAtUtc = _timeProvider.GetUtcNow();
            return new LocalVaultOpenResult(
                session.Name,
                session.OpenedAtUtc,
                session.LastUsedAtUtc,
                session.Provider.List(),
                session.Provider.ListMedia());
        }
    }

    /// <summary>
    /// Imports one explicitly selected media stream into the active browser-owned Vault.
    /// </summary>
    public async Task<MediaObject> ImportMediaAsync(
        string sessionId,
        Stream source,
        long contentLength,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        LocalVaultPreviewProvider provider;
        lock (_sync)
        {
            CleanupExpiredSessionsUnsafe();
            if (!_sessions.TryGetValue(sessionId, out var session))
            {
                throw new InvalidOperationException("Open a Vault before importing media.");
            }

            session.LastUsedAtUtc = _timeProvider.GetUtcNow();
            provider = session.Provider;
        }

        var media = await provider.ImportMediaAsync(
            source,
            contentLength,
            cancellationToken);
        lock (_sync)
        {
            if (_sessions.TryGetValue(sessionId, out var active))
            {
                active.LastUsedAtUtc = _timeProvider.GetUtcNow();
            }
        }

        return media;
    }

    /// <summary>
    /// Opens a verified, bounded media slice for the active browser-owned Vault.
    /// </summary>
    public Stream OpenMediaRead(
        string sessionId,
        Guid mediaObjectId,
        long offset,
        long length)
    {
        lock (_sync)
        {
            CleanupExpiredSessionsUnsafe();
            if (!_sessions.TryGetValue(sessionId, out var session))
            {
                throw new InvalidOperationException("Open a Vault before reading media.");
            }

            session.LastUsedAtUtc = _timeProvider.GetUtcNow();
            return session.Provider.OpenMediaRead(mediaObjectId, offset, length);
        }
    }

    /// <summary>
    /// Locks and removes one browser-owned session.
    /// </summary>
    public void Lock(string sessionId)
    {
        lock (_sync)
        {
            LockUnsafe(sessionId);
        }
    }

    /// <summary>
    /// Creates an encrypted backup in the process-owned backup directory.
    /// </summary>
    public string Backup(string sessionId)
    {
        lock (_sync)
        {
            CleanupExpiredSessionsUnsafe();
            if (!_sessions.TryGetValue(sessionId, out var session))
            {
                throw new InvalidOperationException("Open a Vault before creating a backup.");
            }

            session.LastUsedAtUtc = _timeProvider.GetUtcNow();
            var fileName = $"{session.Name}-{_timeProvider.GetUtcNow():yyyyMMdd-HHmmss-fffffff}.vault.backup";
            var backupPath = Path.Combine(_backupDirectory, fileName);
            return session.Provider.Backup(backupPath);
        }
    }

    /// <summary>
    /// Reads the encrypted project backup manifest for the active session.
    /// </summary>
    public ProjectBackupManifest GetProjectManifest(string sessionId)
    {
        lock (_sync)
        {
            CleanupExpiredSessionsUnsafe();
            if (!_sessions.TryGetValue(sessionId, out var session))
            {
                throw new InvalidOperationException("Open a Vault before reading project backups.");
            }

            session.LastUsedAtUtc = _timeProvider.GetUtcNow();
            return session.Provider.ReadProjectManifest();
        }
    }

    /// <summary>
    /// Saves or updates a folder mapping and synchronizes its opt-in auto-backup worker.
    /// </summary>
    public ulong SaveProjectMapping(string sessionId, ProjectBackupMapping mapping)
    {
        lock (_sync)
        {
            CleanupExpiredSessionsUnsafe();
            if (!_sessions.TryGetValue(sessionId, out var session))
            {
                throw new InvalidOperationException("Open a Vault before saving a folder mapping.");
            }

            session.LastUsedAtUtc = _timeProvider.GetUtcNow();
            var generation = session.Provider.SaveProjectMapping(mapping);
            RefreshAutoBackupEnginesUnsafe(sessionId, session);
            return generation;
        }
    }

    /// <summary>
    /// Removes a folder mapping and stops its auto-backup worker while preserving history.
    /// </summary>
    public ulong RemoveProjectMapping(string sessionId, Guid mappingId)
    {
        lock (_sync)
        {
            CleanupExpiredSessionsUnsafe();
            if (!_sessions.TryGetValue(sessionId, out var session))
            {
                throw new InvalidOperationException("Open a Vault before removing a folder mapping.");
            }

            session.LastUsedAtUtc = _timeProvider.GetUtcNow();
            var generation = session.Provider.RemoveProjectMapping(mappingId);
            RefreshAutoBackupEnginesUnsafe(sessionId, session);
            return generation;
        }
    }

    /// <summary>
    /// Runs an immediate read-only incremental snapshot for the selected mapping.
    /// </summary>
    public ProjectSnapshotReport RunProjectSnapshot(string sessionId, Guid mappingId)
    {
        lock (_sync)
        {
            CleanupExpiredSessionsUnsafe();
            if (!_sessions.TryGetValue(sessionId, out var session))
            {
                throw new InvalidOperationException("Open a Vault before running a snapshot.");
            }

            session.LastUsedAtUtc = _timeProvider.GetUtcNow();
            var manifest = session.Provider.ReadProjectManifest();
            var mapping = manifest.Mappings.FirstOrDefault(item => item.MappingId == mappingId)
                ?? throw new KeyNotFoundException("The selected folder mapping does not exist.");
            return session.Provider.SnapshotProjectFolder(mapping);
        }
    }

    /// <summary>
    /// Restores files under a logical prefix or retained snapshot generation with SHA-256 verification.
    /// </summary>
    public ProjectRestoreReport RestoreProjectSnapshot(
        string sessionId,
        string targetVaultPrefix,
        string destinationDirectory,
        bool overwrite = false,
        ulong? snapshotGeneration = null)
    {
        lock (_sync)
        {
            CleanupExpiredSessionsUnsafe();
            if (!_sessions.TryGetValue(sessionId, out var session))
            {
                throw new InvalidOperationException("Open a Vault before restoring a snapshot.");
            }

            session.LastUsedAtUtc = _timeProvider.GetUtcNow();
            return session.Provider.RestoreProjectFolder(
                targetVaultPrefix,
                destinationDirectory,
                overwrite,
                snapshotGeneration);
        }
    }

    /// <summary>
    /// Gets live auto-backup engine statuses for all configured mappings in the active session.
    /// </summary>
    public IReadOnlyDictionary<Guid, AutoBackupStatus> GetAutoBackupStatuses(string sessionId)
    {
        lock (_sync)
        {
            CleanupExpiredSessionsUnsafe();
            if (!_sessions.TryGetValue(sessionId, out var session))
            {
                return new Dictionary<Guid, AutoBackupStatus>();
            }

            return session.AutoBackupEngines.ToDictionary(
                pair => pair.Key,
                pair => pair.Value.Status);
        }
    }

    /// <summary>
    /// Rotates password and recovery token while the Vault is locked.
    /// </summary>
    public VaultRecoveryResult Recover(
        string name,
        string recoveryToken,
        ReadOnlyMemory<char> newPassword)
    {
        lock (_sync)
        {
            var path = ResolveVaultPath(name);
            LockSessionsForPathUnsafe(path);
            return VaultStore.Recover(path, recoveryToken, newPassword);
        }
    }

    /// <summary>
    /// Verifies one local Vault without opening it.
    /// </summary>
    public VaultVerificationResult Verify(string name) =>
        VaultStore.Verify(ResolveVaultPath(name));

    /// <summary>
    /// Locks every open Vault during host shutdown.
    /// </summary>
    public void Dispose()
    {
        _cleanupTimer.Dispose();
        lock (_sync)
        {
            LockAllUnsafe();
        }
    }

    internal static string GetDefaultVaultDirectory()
    {
        var localApplicationData = Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData);
        var xdgDataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var root = new[]
            {
                localApplicationData,
                xdgDataHome,
                string.IsNullOrWhiteSpace(home) ? null : Path.Combine(home, ".local", "share"),
                string.IsNullOrWhiteSpace(home) ? null : Path.Combine(home, ".atlasum-data")
            }
            .FirstOrDefault(path => !string.IsNullOrWhiteSpace(path));
        if (string.IsNullOrWhiteSpace(root))
        {
            throw new VaultUnavailableException(
                "A stable per-user data directory is required for local Vault storage.");
        }

        return Path.Combine(root, "Atlasum", "Vaults");
    }

    private string ResolveVaultPath(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (name.Length > 80 ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            name is "." or ".." ||
            name.Contains(Path.DirectorySeparatorChar) ||
            name.Contains(Path.AltDirectorySeparatorChar))
        {
            throw new ArgumentException("The Vault name must be a safe file name without path separators.", nameof(name));
        }

        var fileName = name.EndsWith(".vault", StringComparison.OrdinalIgnoreCase)
            ? name
            : name + ".vault";
        var path = Path.GetFullPath(Path.Combine(_vaultDirectory, fileName));
        if (!path.StartsWith(_vaultDirectory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("The Vault path escapes the local Vault directory.", nameof(name));
        }

        return path;
    }

    private void CleanupExpiredSessions()
    {
        lock (_sync)
        {
            CleanupExpiredSessionsUnsafe();
        }
    }

    private void CleanupExpiredSessionsUnsafe()
    {
        var cutoff = _timeProvider.GetUtcNow() - _sessionLifetime;
        foreach (var entry in _sessions)
        {
            if (entry.Value.LastUsedAtUtc <= cutoff)
            {
                LockUnsafe(entry.Key);
            }
        }
    }

    private void LockSessionsForPathUnsafe(string path)
    {
        foreach (var entry in _sessions.Where(
                     entry => string.Equals(
                         entry.Value.Path,
                         path,
                         StringComparison.OrdinalIgnoreCase)))
        {
            LockUnsafe(entry.Key);
        }
    }

    private void LockAllUnsafe()
    {
        foreach (var sessionId in _sessions.Keys.ToArray())
        {
            LockUnsafe(sessionId);
        }
    }

    private void LockUnsafe(string sessionId)
    {
        if (_sessions.TryRemove(sessionId, out var session))
        {
            foreach (var engine in session.AutoBackupEngines.Values)
            {
                engine.PauseForLock();
                engine.Dispose();
            }

            session.AutoBackupEngines.Clear();
            session.Provider.Dispose();
        }
    }

    private void RefreshAutoBackupEnginesUnsafe(string sessionId, OpenSession session)
    {
        var manifest = session.Provider.ReadProjectManifest();
        var activeMappingIds = manifest.Mappings
            .Select(item => item.MappingId)
            .ToHashSet();

        foreach (var existingId in session.AutoBackupEngines.Keys.ToArray())
        {
            if (!activeMappingIds.Contains(existingId))
            {
                session.AutoBackupEngines[existingId].PauseForLock();
                session.AutoBackupEngines[existingId].Dispose();
                session.AutoBackupEngines.Remove(existingId);
            }
        }

        foreach (var mapping in manifest.Mappings)
        {
            if (session.AutoBackupEngines.TryGetValue(mapping.MappingId, out var existing))
            {
                existing.PauseForLock();
                existing.Dispose();
                session.AutoBackupEngines.Remove(mapping.MappingId);
            }

            var engine = new AutoBackupEngine(
                mapping,
                (currentMapping, _) =>
                {
                    lock (_sync)
                    {
                        if (!_sessions.TryGetValue(sessionId, out var activeSession))
                        {
                            return Task.FromResult(false);
                        }

                        if (!Directory.Exists(currentMapping.SourceFolderPath))
                        {
                            return Task.FromResult(false);
                        }

                        activeSession.Provider.SnapshotProjectFolder(currentMapping);
                        return Task.FromResult(true);
                    }
                },
                _timeProvider);
            engine.Start();
            session.AutoBackupEngines[mapping.MappingId] = engine;
        }
    }

    private static void ValidateSessionId(string sessionId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        if (sessionId.Length is < 32 or > 128)
        {
            throw new ArgumentException("The browser session ID has an invalid length.", nameof(sessionId));
        }
    }

    private static void CreatePrivateDirectory(string path)
    {
        Directory.CreateDirectory(path);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                path,
                UnixFileMode.UserRead |
                UnixFileMode.UserWrite |
                UnixFileMode.UserExecute);
            return;
        }

        if (OperatingSystem.IsWindows())
        {
            var directoryInfo = new DirectoryInfo(path);
            var security = directoryInfo.GetAccessControl();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            security.AddAccessRule(
                new FileSystemAccessRule(
                    WindowsIdentity.GetCurrent().User!,
                    FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                    PropagationFlags.None,
                    AccessControlType.Allow));
            directoryInfo.SetAccessControl(security);
        }
    }

    private sealed class OpenSession(
        string path,
        string name,
        LocalVaultPreviewProvider provider,
        DateTimeOffset openedAtUtc,
        DateTimeOffset lastUsedAtUtc)
    {
        public string Path { get; } = path;
        public string Name { get; } = name;
        public LocalVaultPreviewProvider Provider { get; } = provider;
        public DateTimeOffset OpenedAtUtc { get; } = openedAtUtc;
        public DateTimeOffset LastUsedAtUtc { get; set; } = lastUsedAtUtc;
        public Dictionary<Guid, AutoBackupEngine> AutoBackupEngines { get; } = [];
    }
}

/// <summary>
/// Describes a local Vault file without exposing cryptographic material.
/// </summary>
public sealed record LocalVaultSummary(
    string Name,
    VaultStatus Status,
    long SizeBytes,
    VaultVerificationResult Verification);

/// <summary>
/// Describes the currently unlocked browser-owned local Vault session.
/// </summary>
public sealed record LocalVaultOpenResult(
    string Name,
    DateTimeOffset OpenedAtUtc,
    DateTimeOffset LastUsedAtUtc,
    IReadOnlyList<VaultPreviewItem> Entries,
    IReadOnlyList<MediaObject> Media);
