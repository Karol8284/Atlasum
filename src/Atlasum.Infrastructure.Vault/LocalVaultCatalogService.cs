using System.Collections.Concurrent;
using System.Security.AccessControl;
using System.Security.Principal;
using Atlasum.Application.Vault;
using Atlasum.Vault;

namespace Atlasum.Infrastructure.Vault;

/// <summary>
/// Manages local Vault files and browser-owned preview sessions for a Web or MAUI host.
/// Supports multiple simultaneously unlocked Vaults per browser session.
/// </summary>
public sealed class LocalVaultCatalogService : IDisposable, IVaultHostCapability
{
    public static readonly TimeSpan DefaultSessionLifetime = TimeSpan.FromMinutes(15);

    private readonly string _vaultDirectory;
    private readonly string _backupDirectory;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _sessionLifetime;
    private readonly ConcurrentDictionary<string, BrowserSessionGroup> _sessions = new();
    private readonly Timer _cleanupTimer;
    private readonly object _sync = new();

    /// <summary>
    /// Creates the local Vault catalog owned by one host process.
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
    /// Opens one Vault for a browser-owned session ID without locking other unlocked Vaults in the same session.
    /// </summary>
    public LocalVaultOpenResult Open(
        string sessionId,
        string name,
        ReadOnlyMemory<char> password)
    {
        lock (_sync)
        {
            ValidateSessionId(sessionId);
            CleanupExpiredSessionsUnsafe();
            var path = ResolveVaultPath(name);
            var vaultKey = Path.GetFileNameWithoutExtension(path);

            var group = _sessions.GetOrAdd(sessionId, _ => new BrowserSessionGroup());
            LockSingleVaultUnsafe(group, vaultKey);

            var provider = LocalVaultPreviewProvider.Open(path, password);
            var now = _timeProvider.GetUtcNow();
            var session = new OpenSession(
                path,
                vaultKey,
                provider,
                now,
                now);
            group.Vaults[vaultKey] = session;
            group.ActiveVaultName = vaultKey;

            RefreshAutoBackupEnginesUnsafe(sessionId, session);
            return ToOpenResult(session);
        }
    }

    /// <summary>
    /// Selects an already unlocked Vault as the active view for this browser session.
    /// </summary>
    public LocalVaultOpenResult SelectActiveVault(string sessionId, string name)
    {
        lock (_sync)
        {
            CleanupExpiredSessionsUnsafe();
            if (!_sessions.TryGetValue(sessionId, out var group) ||
                !group.Vaults.TryGetValue(name, out var session))
            {
                throw new InvalidOperationException($"Vault '{name}' is not currently unlocked in this session.");
            }

            session.LastUsedAtUtc = _timeProvider.GetUtcNow();
            group.ActiveVaultName = session.Name;
            return ToOpenResult(session);
        }
    }

    /// <summary>
    /// Gets the currently active unlocked Vault for this browser session, or null if none are open.
    /// </summary>
    public LocalVaultOpenResult? GetOpenSession(string sessionId)
    {
        lock (_sync)
        {
            CleanupExpiredSessionsUnsafe();
            var session = GetActiveSessionUnsafe(sessionId);
            if (session is null)
            {
                return null;
            }

            session.LastUsedAtUtc = _timeProvider.GetUtcNow();
            return ToOpenResult(session);
        }
    }

    /// <summary>
    /// Lists all currently unlocked Vaults for this browser session.
    /// </summary>
    public IReadOnlyList<LocalVaultOpenResult> GetOpenSessions(string sessionId)
    {
        lock (_sync)
        {
            CleanupExpiredSessionsUnsafe();
            if (!_sessions.TryGetValue(sessionId, out var group) || group.Vaults.Count == 0)
            {
                return [];
            }

            var now = _timeProvider.GetUtcNow();
            return group.Vaults.Values
                .OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
                .Select(item =>
                {
                    item.LastUsedAtUtc = now;
                    return ToOpenResult(item);
                })
                .ToArray();
        }
    }

    /// <summary>
    /// Imports one explicitly selected media stream into the active unlocked Vault.
    /// </summary>
    public async Task<MediaObject> ImportMediaAsync(
        string sessionId,
        Stream source,
        long contentLength,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        LocalVaultPreviewProvider provider;
        string activeName;
        lock (_sync)
        {
            CleanupExpiredSessionsUnsafe();
            var session = GetActiveSessionUnsafe(sessionId)
                ?? throw new InvalidOperationException("Open a Vault before importing media.");
            session.LastUsedAtUtc = _timeProvider.GetUtcNow();
            provider = session.Provider;
            activeName = session.Name;
        }

        var media = await provider.ImportMediaAsync(
            source,
            contentLength,
            cancellationToken);
        lock (_sync)
        {
            if (_sessions.TryGetValue(sessionId, out var group) &&
                group.Vaults.TryGetValue(activeName, out var active))
            {
                active.LastUsedAtUtc = _timeProvider.GetUtcNow();
            }
        }

        return media;
    }

    /// <summary>
    /// Opens a verified, bounded media slice from the active or any unlocked Vault in this session.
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
            if (!_sessions.TryGetValue(sessionId, out var group) || group.Vaults.Count == 0)
            {
                throw new InvalidOperationException("Open a Vault before reading media.");
            }

            var now = _timeProvider.GetUtcNow();
            if (group.ActiveVaultName is not null &&
                group.Vaults.TryGetValue(group.ActiveVaultName, out var active) &&
                active.Provider.ListMedia().Any(item => item.Id == mediaObjectId))
            {
                active.LastUsedAtUtc = now;
                return active.Provider.OpenMediaRead(mediaObjectId, offset, length);
            }

            foreach (var session in group.Vaults.Values)
            {
                if (session.Provider.ListMedia().Any(item => item.Id == mediaObjectId))
                {
                    session.LastUsedAtUtc = now;
                    return session.Provider.OpenMediaRead(mediaObjectId, offset, length);
                }
            }

            throw new KeyNotFoundException("The media object does not exist in any unlocked Vault.");
        }
    }

    /// <summary>
    /// Locks ALL unlocked Vaults for this browser session.
    /// </summary>
    public void Lock(string sessionId)
    {
        lock (_sync)
        {
            LockAllForSessionUnsafe(sessionId);
        }
    }

    /// <summary>
    /// Locks one specific unlocked Vault while keeping other unlocked Vaults in this session open.
    /// </summary>
    public void LockVault(string sessionId, string name)
    {
        lock (_sync)
        {
            if (!_sessions.TryGetValue(sessionId, out var group))
            {
                return;
            }

            LockSingleVaultUnsafe(group, name);
            if (group.Vaults.Count == 0)
            {
                _sessions.TryRemove(sessionId, out _);
            }
        }
    }

    /// <summary>
    /// Creates an encrypted backup of the active Vault in the process-owned backup directory.
    /// </summary>
    public string Backup(string sessionId)
    {
        lock (_sync)
        {
            CleanupExpiredSessionsUnsafe();
            var session = GetActiveSessionUnsafe(sessionId)
                ?? throw new InvalidOperationException("Open a Vault before creating a backup.");
            session.LastUsedAtUtc = _timeProvider.GetUtcNow();
            var fileName = $"{session.Name}-{_timeProvider.GetUtcNow():yyyyMMdd-HHmmss-fffffff}.vault.backup";
            var backupPath = Path.Combine(_backupDirectory, fileName);
            return session.Provider.Backup(backupPath);
        }
    }

    /// <summary>
    /// Reads the encrypted project backup manifest for the active Vault.
    /// </summary>
    public ProjectBackupManifest GetProjectManifest(string sessionId)
    {
        lock (_sync)
        {
            CleanupExpiredSessionsUnsafe();
            var session = GetActiveSessionUnsafe(sessionId)
                ?? throw new InvalidOperationException("Open a Vault before reading project backups.");
            session.LastUsedAtUtc = _timeProvider.GetUtcNow();
            return session.Provider.ReadProjectManifest();
        }
    }

    /// <summary>
    /// Saves or updates a folder mapping in the active Vault and synchronizes its opt-in auto-backup worker.
    /// </summary>
    public ulong SaveProjectMapping(string sessionId, ProjectBackupMapping mapping)
    {
        lock (_sync)
        {
            CleanupExpiredSessionsUnsafe();
            var session = GetActiveSessionUnsafe(sessionId)
                ?? throw new InvalidOperationException("Open a Vault before saving a folder mapping.");
            session.LastUsedAtUtc = _timeProvider.GetUtcNow();
            var generation = session.Provider.SaveProjectMapping(mapping);
            RefreshAutoBackupEnginesUnsafe(sessionId, session);
            return generation;
        }
    }

    /// <summary>
    /// Removes a folder mapping from the active Vault and stops its auto-backup worker while preserving history.
    /// </summary>
    public ulong RemoveProjectMapping(string sessionId, Guid mappingId)
    {
        lock (_sync)
        {
            CleanupExpiredSessionsUnsafe();
            var session = GetActiveSessionUnsafe(sessionId)
                ?? throw new InvalidOperationException("Open a Vault before removing a folder mapping.");
            session.LastUsedAtUtc = _timeProvider.GetUtcNow();
            var generation = session.Provider.RemoveProjectMapping(mappingId);
            RefreshAutoBackupEnginesUnsafe(sessionId, session);
            return generation;
        }
    }

    /// <summary>
    /// Runs an immediate read-only incremental snapshot for the selected mapping in the active Vault.
    /// </summary>
    public ProjectSnapshotReport RunProjectSnapshot(string sessionId, Guid mappingId)
    {
        lock (_sync)
        {
            CleanupExpiredSessionsUnsafe();
            var session = GetActiveSessionUnsafe(sessionId)
                ?? throw new InvalidOperationException("Open a Vault before running a snapshot.");
            session.LastUsedAtUtc = _timeProvider.GetUtcNow();
            var manifest = session.Provider.ReadProjectManifest();
            var mapping = manifest.Mappings.FirstOrDefault(item => item.MappingId == mappingId)
                ?? throw new KeyNotFoundException("The selected folder mapping does not exist.");
            return session.Provider.SnapshotProjectFolder(mapping, _timeProvider);
        }
    }

    /// <summary>
    /// Resumes project history cleanup after the user confirms that a mass change is intentional.
    /// </summary>
    public ulong ResumeProjectRetention(string sessionId, Guid mappingId)
    {
        lock (_sync)
        {
            CleanupExpiredSessionsUnsafe();
            var session = GetActiveSessionUnsafe(sessionId)
                ?? throw new InvalidOperationException("Open a Vault before resuming retention.");
            session.LastUsedAtUtc = _timeProvider.GetUtcNow();
            return session.Provider.ResumeProjectRetention(mappingId, _timeProvider);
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
            var session = GetActiveSessionUnsafe(sessionId)
                ?? throw new InvalidOperationException("Open a Vault before restoring a snapshot.");
            session.LastUsedAtUtc = _timeProvider.GetUtcNow();
            return session.Provider.RestoreProjectFolder(
                targetVaultPrefix,
                destinationDirectory,
                overwrite,
                snapshotGeneration);
        }
    }

    /// <summary>
    /// Opens a verified zeroing stream for one project file from the active or any unlocked Vault in this session.
    /// </summary>
    public (ProjectFileRecord Record, Stream Stream) OpenProjectFileRead(string sessionId, Guid fileId)
    {
        lock (_sync)
        {
            CleanupExpiredSessionsUnsafe();
            if (!_sessions.TryGetValue(sessionId, out var group) || group.Vaults.Count == 0)
            {
                throw new InvalidOperationException("Open a Vault before reading project files.");
            }

            var now = _timeProvider.GetUtcNow();
            if (group.ActiveVaultName is not null &&
                group.Vaults.TryGetValue(group.ActiveVaultName, out var active) &&
                active.Provider.ReadProjectManifest().Files.Any(item => item.Id == fileId))
            {
                active.LastUsedAtUtc = now;
                return active.Provider.OpenProjectFileRead(fileId);
            }

            foreach (var session in group.Vaults.Values)
            {
                if (session.Provider.ReadProjectManifest().Files.Any(item => item.Id == fileId))
                {
                    session.LastUsedAtUtc = now;
                    return session.Provider.OpenProjectFileRead(fileId);
                }
            }

            throw new KeyNotFoundException($"Project file '{fileId}' was not found in any unlocked Vault.");
        }
    }

    /// <summary>
    /// Exports one verified project file from the active Vault into a destination directory.
    /// </summary>
    public string ExportProjectFile(
        string sessionId,
        Guid fileId,
        string destinationDirectory,
        bool overwrite = false)
    {
        lock (_sync)
        {
            CleanupExpiredSessionsUnsafe();
            var session = GetActiveSessionUnsafe(sessionId)
                ?? throw new InvalidOperationException("Open a Vault before exporting a file.");
            session.LastUsedAtUtc = _timeProvider.GetUtcNow();
            return session.Provider.ExportProjectFile(fileId, destinationDirectory, overwrite);
        }
    }

    /// <summary>
    /// Removes one file from the active Vault index while keeping retained snapshot history intact.
    /// </summary>
    public ulong DeleteProjectFile(string sessionId, Guid fileId)
    {
        lock (_sync)
        {
            CleanupExpiredSessionsUnsafe();
            var session = GetActiveSessionUnsafe(sessionId)
                ?? throw new InvalidOperationException("Open a Vault before deleting a file.");
            session.LastUsedAtUtc = _timeProvider.GetUtcNow();
            return session.Provider.DeleteProjectFile(fileId);
        }
    }

    /// <summary>
    /// Gets live auto-backup engine statuses for all configured mappings in the active Vault.
    /// </summary>
    public IReadOnlyDictionary<Guid, AutoBackupStatus> GetAutoBackupStatuses(string sessionId)
    {
        lock (_sync)
        {
            CleanupExpiredSessionsUnsafe();
            var session = GetActiveSessionUnsafe(sessionId);
            if (session is null)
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

    private OpenSession? GetActiveSessionUnsafe(string sessionId)
    {
        if (!_sessions.TryGetValue(sessionId, out var group) || group.Vaults.Count == 0)
        {
            return null;
        }

        if (group.ActiveVaultName is not null &&
            group.Vaults.TryGetValue(group.ActiveVaultName, out var active))
        {
            return active;
        }

        var fallback = group.Vaults.Values
            .OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .First();
        group.ActiveVaultName = fallback.Name;
        return fallback;
    }

    private static LocalVaultOpenResult ToOpenResult(OpenSession session) =>
        new(
            session.Name,
            session.OpenedAtUtc,
            session.LastUsedAtUtc,
            session.Provider.List(),
            session.Provider.ListMedia());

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
        foreach (var (sessionId, group) in _sessions.ToArray())
        {
            foreach (var (vaultName, session) in group.Vaults.ToArray())
            {
                if (session.LastUsedAtUtc <= cutoff)
                {
                    LockSingleVaultUnsafe(group, vaultName);
                }
            }

            if (group.Vaults.Count == 0)
            {
                _sessions.TryRemove(sessionId, out _);
            }
        }
    }

    private void LockSessionsForPathUnsafe(string path)
    {
        foreach (var (sessionId, group) in _sessions.ToArray())
        {
            foreach (var (vaultName, session) in group.Vaults.ToArray())
            {
                if (string.Equals(session.Path, path, StringComparison.OrdinalIgnoreCase))
                {
                    LockSingleVaultUnsafe(group, vaultName);
                }
            }

            if (group.Vaults.Count == 0)
            {
                _sessions.TryRemove(sessionId, out _);
            }
        }
    }

    private void LockAllUnsafe()
    {
        foreach (var sessionId in _sessions.Keys.ToArray())
        {
            LockAllForSessionUnsafe(sessionId);
        }
    }

    private void LockAllForSessionUnsafe(string sessionId)
    {
        if (_sessions.TryRemove(sessionId, out var group))
        {
            foreach (var vaultName in group.Vaults.Keys.ToArray())
            {
                LockSingleVaultUnsafe(group, vaultName);
            }
        }
    }

    private static void LockSingleVaultUnsafe(BrowserSessionGroup group, string vaultName)
    {
        if (group.Vaults.Remove(vaultName, out var session))
        {
            DisposeOpenSession(session);
        }

        if (string.Equals(group.ActiveVaultName, vaultName, StringComparison.OrdinalIgnoreCase))
        {
            group.ActiveVaultName = group.Vaults.Keys
                .OrderBy(key => key, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();
        }
    }

    private static void DisposeOpenSession(OpenSession session)
    {
        foreach (var engine in session.AutoBackupEngines.Values)
        {
            engine.PauseForLock();
            engine.Dispose();
        }

        session.AutoBackupEngines.Clear();
        session.Provider.Dispose();
    }

    private void RefreshAutoBackupEnginesUnsafe(string sessionId, OpenSession session)
    {
        if (OperatingSystem.IsAndroid())
        {
            foreach (var engine in session.AutoBackupEngines.Values)
            {
                engine.PauseForLock();
                engine.Dispose();
            }

            session.AutoBackupEngines.Clear();
            return;
        }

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

            var vaultName = session.Name;
            var engine = new AutoBackupEngine(
                mapping,
                (currentMapping, _) =>
                {
                    lock (_sync)
                    {
                        if (!_sessions.TryGetValue(sessionId, out var group) ||
                            !group.Vaults.TryGetValue(vaultName, out var activeSession))
                        {
                            return Task.FromResult(new AutoBackupResult(false, []));
                        }

                        if (!Directory.Exists(currentMapping.SourceFolderPath))
                        {
                            return Task.FromResult(new AutoBackupResult(false, []));
                        }

                        var report = activeSession.Provider.SnapshotProjectFolder(
                            currentMapping,
                            _timeProvider);
                        return Task.FromResult(new AutoBackupResult(
                            report.Errors.Count == 0,
                            report.Errors));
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

    private sealed class BrowserSessionGroup
    {
        public Dictionary<string, OpenSession> Vaults { get; } = new(StringComparer.OrdinalIgnoreCase);
        public string? ActiveVaultName { get; set; }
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
