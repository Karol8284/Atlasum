using System.Collections.Concurrent;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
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
    private readonly string _registryPath;
    private readonly FileStream _catalogLock;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _sessionLifetime;
    private readonly ConcurrentDictionary<string, BrowserSessionGroup> _sessions = new();
    private readonly Dictionary<string, VaultRegistration> _registrations =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Timer _cleanupTimer;
    private readonly object _sync = new();
    private static readonly JsonSerializerOptions RegistryJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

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
        _registryPath = Path.Combine(_vaultDirectory, ".vault-registry.json");
        _timeProvider = timeProvider ?? TimeProvider.System;
        _sessionLifetime = sessionLifetime ?? DefaultSessionLifetime;
        CreatePrivateDirectory(_vaultDirectory);
        CreatePrivateDirectory(_backupDirectory);
        try
        {
            _catalogLock = new FileStream(
                Path.Combine(_vaultDirectory, ".vault-registry.lock"),
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None);
        }
        catch (IOException exception)
        {
            throw new VaultUnavailableException(
                "The local Vault catalog is already owned by another host or cannot be locked.",
                exception);
        }

        try
        {
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(
                    _catalogLock.Name,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }

            LoadRegistryUnsafe();
            _cleanupTimer = new Timer(
                _ => CleanupExpiredSessions(),
                null,
                TimeSpan.FromMinutes(1),
                TimeSpan.FromMinutes(1));
        }
        catch
        {
            _catalogLock.Dispose();
            throw;
        }
    }

    /// <inheritdoc />
    public bool CanManageLocalVaults => true;

    /// <summary>
    /// Lists local Vault files without opening them.
    /// </summary>
    public IReadOnlyList<LocalVaultSummary> List()
    {
        lock (_sync)
        {
            return _registrations.Values
                .OrderBy(registration => registration.Name, StringComparer.OrdinalIgnoreCase)
                .Select(registration =>
                {
                    if (!File.Exists(registration.Path))
                    {
                        return new LocalVaultSummary(
                            registration.Name,
                            VaultStatus.Unavailable,
                            0,
                            VaultVerificationResult.Failure(
                                VaultVerificationLevel.Structural,
                                "Vault location is unavailable."));
                    }

                    try
                    {
                        var currentVaultId = VaultStore.GetVaultId(registration.Path);
                        if (currentVaultId != registration.VaultId)
                        {
                            return new LocalVaultSummary(
                                registration.Name,
                                VaultStatus.Unavailable,
                                new FileInfo(registration.Path).Length,
                                VaultVerificationResult.Failure(
                                    VaultVerificationLevel.Structural,
                                    "The registered Vault file was replaced."));
                        }

                        return new LocalVaultSummary(
                            registration.Name,
                            VaultStore.GetStatus(registration.Path),
                            new FileInfo(registration.Path).Length,
                            VaultStore.Verify(registration.Path));
                    }
                    catch (VaultException)
                    {
                        return new LocalVaultSummary(
                            registration.Name,
                            VaultStatus.Unavailable,
                            0,
                            VaultVerificationResult.Failure(
                                VaultVerificationLevel.Structural,
                                "The registered Vault is unavailable."));
                    }
                    catch (Exception exception) when (
                        exception is IOException
                        or UnauthorizedAccessException)
                    {
                        return new LocalVaultSummary(
                            registration.Name,
                            VaultStatus.Unavailable,
                            0,
                            VaultVerificationResult.Failure(
                                VaultVerificationLevel.Structural,
                                "The registered Vault is unavailable."));
                    }
                })
                .ToArray();
        }
    }

    /// <summary>
    /// Creates one new local Vault and returns the one-time recovery token.
    /// </summary>
    public VaultCreationResult Create(string name, ReadOnlyMemory<char> password)
    {
        lock (_sync)
        {
            var normalizedName = NormalizeVaultName(name);
            var path = ResolveNewVaultPath(normalizedName);
            if (_registrations.ContainsKey(normalizedName))
            {
                throw new ArgumentException("A Vault with this name is already registered.", nameof(name));
            }

            var created = VaultStore.Create(path, password);
            var vaultId = VaultStore.GetVaultId(path);
            _registrations.Add(
                normalizedName,
                new VaultRegistration(normalizedName, path, vaultId));
            try
            {
                SaveRegistryUnsafe();
            }
            catch (Exception exception)
            {
                _registrations.Remove(normalizedName);
                created.Dispose();
                try
                {
                    File.Delete(path);
                }
                catch (Exception cleanupException) when (
                    cleanupException is IOException
                    or UnauthorizedAccessException)
                {
                    throw new VaultUnavailableException(
                        "The Vault file was created but the registry could not be updated and cleanup failed.",
                        cleanupException);
                }

                throw new VaultUnavailableException(
                    "The Vault file was created but the registry could not be updated.",
                    exception);
            }

            return created;
        }
    }

    /// <summary>
    /// Registers an explicitly selected existing Vault file without copying or moving it.
    /// </summary>
    public void Register(string name, string vaultPath)
    {
        lock (_sync)
        {
            var normalizedName = NormalizeVaultName(name);
            ArgumentException.ThrowIfNullOrWhiteSpace(vaultPath);

            var fullPath = Path.GetFullPath(vaultPath);
            if (!string.Equals(
                    Path.GetExtension(fullPath),
                    ".vault",
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("The selected file must have a .vault extension.", nameof(vaultPath));
            }

            if (!File.Exists(fullPath))
            {
                throw new FileNotFoundException("The selected Vault file does not exist.", fullPath);
            }

            var verification = VaultStore.Verify(fullPath);
            if (!verification.IsValid)
            {
                throw new VaultUnavailableException(
                    "The selected file is not a structurally valid Vault.");
            }
            var vaultId = VaultStore.GetVaultId(fullPath);

            if (_registrations.TryGetValue(normalizedName, out var existing) &&
                !ArePathsEqual(existing.Path, fullPath) &&
                existing.VaultId != vaultId)
            {
                throw new ArgumentException("A Vault with this name is already registered.", nameof(name));
            }

            var otherName = _registrations
                .Where(pair =>
                    !string.Equals(pair.Key, normalizedName, StringComparison.OrdinalIgnoreCase) &&
                    pair.Value.VaultId == vaultId)
                .Select(pair => pair.Key)
                .FirstOrDefault();
            if (otherName is not null)
            {
                throw new ArgumentException(
                    $"The selected Vault file is already registered as '{otherName}'.",
                    nameof(vaultPath));
            }

            var previous = existing;
            _registrations[normalizedName] =
                new VaultRegistration(normalizedName, fullPath, vaultId);
            try
            {
                SaveRegistryUnsafe();
            }
            catch
            {
                if (previous is null)
                {
                    _registrations.Remove(normalizedName);
                }
                else
                {
                    _registrations[normalizedName] = previous;
                }
                throw;
            }

            if (previous is not null &&
                (previous.VaultId != vaultId ||
                 !ArePathsEqual(previous.Path, fullPath)))
            {
                LockSessionsForNameUnsafe(normalizedName);
            }
            else if (previous is not null)
            {
                ValidateRegisteredSessionsUnsafe();
            }
        }
    }

    /// <summary>
    /// Removes a Vault from the host registry while preserving its file on disk.
    /// </summary>
    public void Hide(string name)
    {
        lock (_sync)
        {
            var normalizedName = NormalizeVaultName(name);
            if (!_registrations.TryGetValue(normalizedName, out var registration))
            {
                throw new InvalidOperationException($"Vault '{normalizedName}' is not registered.");
            }

            _registrations.Remove(normalizedName);
            try
            {
                SaveRegistryUnsafe();
            }
            catch
            {
                _registrations[normalizedName] = registration;
                throw;
            }

            LockSessionsForNameUnsafe(normalizedName);
        }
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
            var vaultKey = NormalizeVaultName(name);
            if (!_registrations.TryGetValue(vaultKey, out var registration))
            {
                throw new InvalidOperationException(
                    $"Vault '{vaultKey}' is not registered.");
            }

            var group = _sessions.GetOrAdd(sessionId, _ => new BrowserSessionGroup());
            LockSingleVaultUnsafe(group, vaultKey);

            var provider = LocalVaultPreviewProvider.Open(
                path,
                password,
                registration.VaultId);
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
            var vaultKey = NormalizeVaultName(name);
            if (!_sessions.TryGetValue(sessionId, out var group) ||
                !group.Vaults.TryGetValue(vaultKey, out var session))
            {
                throw new InvalidOperationException($"Vault '{name}' is not currently unlocked in this session.");
            }

            if (!ValidateRegisteredSessionUnsafe(group, vaultKey, session))
            {
                throw new InvalidOperationException(
                    $"Vault '{name}' changed on disk and its stale session was locked.");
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
            while (true)
            {
                var session = GetActiveSessionUnsafe(sessionId);
                if (session is null)
                {
                    return null;
                }

                var group = _sessions[sessionId];
                var vaultName = group.ActiveVaultName!;
                session.LastUsedAtUtc = _timeProvider.GetUtcNow();
                try
                {
                    return ToOpenResult(session);
                }
                catch (Exception exception) when (
                    exception is VaultException
                    or IOException
                    or UnauthorizedAccessException
                    or ArgumentException
                    or InvalidOperationException)
                {
                    LockSingleVaultUnsafe(group, vaultName);
                    if (group.Vaults.Count == 0)
                    {
                        _sessions.TryRemove(sessionId, out _);
                        return null;
                    }
                }
            }
        }
    }

    /// <summary>
    /// Lists all currently unlocked Vaults for this browser session.
    /// </summary>
    public IReadOnlyList<LocalVaultOpenResult> GetOpenSessions(string sessionId)
        => GetOpenSessionSnapshot(sessionId).Sessions;

    /// <summary>
    /// Reads the browser session's open Vaults and active view without waiting for busy previews.
    /// A busy Vault is represented without preview content until validation can complete.
    /// </summary>
    public (IReadOnlyList<LocalVaultOpenResult> Sessions, LocalVaultOpenResult? Active)
        GetOpenSessionSnapshot(string sessionId)
    {
        lock (_sync)
        {
            CleanupExpiredSessionsUnsafe();
            if (!_sessions.TryGetValue(sessionId, out var group) || group.Vaults.Count == 0)
            {
                return ([], null);
            }

            var now = _timeProvider.GetUtcNow();
            var openSessions = new List<LocalVaultOpenResult>(group.Vaults.Count);
            foreach (var (vaultName, session) in group.Vaults.ToArray())
            {
                session.LastUsedAtUtc = now;
                try
                {
                    var snapshot = session.Provider.TryGetPreviewSnapshot();
                    openSessions.Add(snapshot is not null
                        ? ToOpenResult(session, snapshot.Value)
                        : new LocalVaultOpenResult(
                            session.Name,
                            session.OpenedAtUtc,
                            session.LastUsedAtUtc,
                            [],
                            [])
                        {
                            IsPreviewAvailable = false
                        });
                }
                catch (Exception exception) when (
                    exception is VaultException
                    or IOException
                    or UnauthorizedAccessException
                    or ArgumentException
                    or InvalidOperationException)
                {
                    LockSingleVaultUnsafe(group, vaultName);
                }
            }

            if (group.Vaults.Count == 0)
            {
                _sessions.TryRemove(sessionId, out _);
                return ([], null);
            }

            var sessions = openSessions
                .OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            var active = group.ActiveVaultName is null
                ? null
                : sessions.SingleOrDefault(item =>
                    string.Equals(item.Name, group.ActiveVaultName, StringComparison.OrdinalIgnoreCase));
            return (sessions, active);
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
                group.Vaults.TryGetValue(group.ActiveVaultName, out var active))
            {
                var stream = active.Provider.TryOpenMediaRead(mediaObjectId, offset, length);
                if (stream is not null)
                {
                    active.LastUsedAtUtc = now;
                    return stream;
                }
            }

            foreach (var session in group.Vaults.Values)
            {
                if (session.Name == group.ActiveVaultName)
                {
                    continue;
                }

                var stream = session.Provider.TryOpenMediaRead(mediaObjectId, offset, length);
                if (stream is not null)
                {
                    session.LastUsedAtUtc = now;
                    return stream;
                }
            }

            throw new KeyNotFoundException("The media object does not exist in any unlocked Vault.");
        }
    }

    /// <summary>
    /// Selects an HTTP range and opens its content with one active-file validation in the active Vault.
    /// </summary>
    public (MediaObject Media, MediaRangeResult Range, Stream? Stream)? OpenMediaPreview(
        string sessionId,
        Guid mediaObjectId,
        string rangeHeader)
    {
        lock (_sync)
        {
            CleanupExpiredSessionsUnsafe();
            var session = GetActiveSessionUnsafe(sessionId)
                ?? throw new InvalidOperationException("Open a Vault before reading media.");
            var preview = session.Provider.TryOpenMediaPreview(mediaObjectId, rangeHeader);
            if (preview is not null)
            {
                session.LastUsedAtUtc = _timeProvider.GetUtcNow();
            }

            return preview;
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

            LockSingleVaultUnsafe(group, NormalizeVaultName(name));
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
            var vaultKey = NormalizeVaultName(name);
            if (!_registrations.TryGetValue(vaultKey, out var registration))
            {
                throw new InvalidOperationException(
                    $"Vault '{vaultKey}' is not registered.");
            }

            return VaultStore.Recover(
                path,
                recoveryToken,
                newPassword,
                registration.VaultId);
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
        try
        {
            _cleanupTimer.Dispose();
            lock (_sync)
            {
                LockAllUnsafe();
            }
        }
        finally
        {
            _catalogLock.Dispose();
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

    private void LoadRegistryUnsafe()
    {
        if (!File.Exists(_registryPath))
        {
            foreach (var path in Directory.EnumerateFiles(
                         _vaultDirectory,
                         "*.vault",
                         SearchOption.TopDirectoryOnly)
                     .Where(path => !string.Equals(
                         Path.GetDirectoryName(path),
                         _backupDirectory,
                         PathComparison)))
            {
                string name;
                string fullPath;
                Guid vaultId;
                try
                {
                    name = NormalizeVaultName(Path.GetFileNameWithoutExtension(path));
                    fullPath = Path.GetFullPath(path);
                    vaultId = VaultStore.GetVaultId(fullPath);
                }
                catch (Exception exception) when (
                    exception is VaultException
                    or IOException
                    or UnauthorizedAccessException
                    or ArgumentException
                    or NotSupportedException)
                {
                    Console.Error.WriteLine(
                        "A legacy Vault file was skipped during registry migration because it is invalid, unsupported, or unavailable.");
                    continue;
                }

                if (_registrations.ContainsKey(name))
                {
                    throw new VaultUnavailableException(
                        $"Legacy Vault names collide after case normalization: '{name}'.");
                }

                if (_registrations.Values.Any(
                        registration => registration.VaultId == vaultId))
                {
                    throw new VaultUnavailableException(
                        "Legacy registry migration found duplicate Vault IDs.");
                }

                _registrations[name] =
                    new VaultRegistration(name, fullPath, vaultId);
            }

            SaveRegistryUnsafe();
            return;
        }

        try
        {
            var document = JsonSerializer.Deserialize<VaultRegistryDocument>(
                File.ReadAllText(_registryPath),
                RegistryJsonOptions);
            if (document is null)
            {
                throw new InvalidOperationException("Vault registry is empty.");
            }
            if (document.Registrations is null)
            {
                throw new InvalidOperationException(
                    "Vault registry is missing the Registrations array.");
            }

            foreach (var entry in document.Registrations)
            {
                if (entry is null)
                {
                    throw new InvalidOperationException("Vault registry contains an invalid entry.");
                }

                var name = NormalizeVaultName(entry.Name);
                if (!Path.IsPathFullyQualified(entry.Path) ||
                    !string.Equals(
                        Path.GetExtension(entry.Path),
                        ".vault",
                        StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException(
                        "Vault registry contains an invalid absolute .vault path.");
                }
                if (entry.VaultId == Guid.Empty)
                {
                    throw new InvalidOperationException(
                        "Vault registry contains an entry without a stable Vault ID.");
                }

                var path = Path.GetFullPath(entry.Path);
                if (_registrations.ContainsKey(name))
                {
                    throw new InvalidOperationException(
                        $"Vault registry contains duplicate name '{name}'.");
                }
                if (_registrations.Values.Any(
                        registration => registration.VaultId == entry.VaultId))
                {
                    throw new InvalidOperationException(
                        "Vault registry contains duplicate Vault IDs.");
                }

                _registrations[name] =
                    new VaultRegistration(name, path, entry.VaultId);
            }
        }
        catch (Exception exception) when (
            exception is JsonException
            or ArgumentException
            or InvalidOperationException
            or IOException
            or UnauthorizedAccessException
            or NotSupportedException)
        {
            throw new VaultUnavailableException(
                "The local Vault registry is invalid or unavailable.",
                exception);
        }
    }

    private void SaveRegistryUnsafe()
    {
        var document = new VaultRegistryDocument
        {
            Registrations = _registrations.Values
                .Select(registration => new VaultRegistryEntry
                {
                    Name = registration.Name,
                    Path = registration.Path,
                    VaultId = registration.VaultId
                })
                .OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray()
        };
        var json = JsonSerializer.Serialize(document, RegistryJsonOptions);
        var temporaryPath = _registryPath + $".{Guid.NewGuid():N}.tmp";

        try
        {
            File.WriteAllText(temporaryPath, json);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(
                    temporaryPath,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }

            File.Move(temporaryPath, _registryPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    private static LocalVaultOpenResult ToOpenResult(OpenSession session)
    {
        var snapshot = session.Provider.GetPreviewSnapshot();
        return ToOpenResult(session, snapshot);
    }

    private static LocalVaultOpenResult ToOpenResult(
        OpenSession session,
        (IReadOnlyList<VaultPreviewItem> Entries, MediaManifest Media) snapshot)
    {
        return new LocalVaultOpenResult(
            session.Name,
            session.OpenedAtUtc,
            session.LastUsedAtUtc,
            snapshot.Entries,
            snapshot.Media.Objects);
    }

    private string ResolveVaultPath(string name)
    {
        var normalizedName = NormalizeVaultName(name);
        if (!_registrations.TryGetValue(normalizedName, out var registration))
        {
            throw new InvalidOperationException($"Vault '{normalizedName}' is not registered.");
        }

        if (!File.Exists(registration.Path))
        {
            throw new VaultUnavailableException(
                $"Vault '{normalizedName}' is not available at its registered location.");
        }

        var currentVaultId = VaultStore.GetVaultId(registration.Path);
        if (currentVaultId != registration.VaultId)
        {
            throw new VaultUnavailableException(
                "The registered Vault file was replaced by a different Vault.");
        }

        return registration.Path;
    }

    private string ResolveNewVaultPath(string normalizedName)
    {
        var path = Path.GetFullPath(
            Path.Combine(_vaultDirectory, normalizedName + ".vault"));
        if (!path.StartsWith(
                _vaultDirectory + Path.DirectorySeparatorChar,
                PathComparison))
        {
            throw new ArgumentException(
                "The Vault path escapes the local Vault directory.",
                nameof(normalizedName));
        }

        return path;
    }

    private static string NormalizeVaultName(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var normalizedName = name.Trim();
        while (normalizedName.EndsWith(".vault", StringComparison.OrdinalIgnoreCase))
        {
            normalizedName = normalizedName[..^".vault".Length].TrimEnd();
        }

        if (normalizedName.Length == 0 ||
            normalizedName.Length > 80 ||
            normalizedName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            normalizedName is "." or ".." ||
            normalizedName.Contains(Path.DirectorySeparatorChar) ||
            normalizedName.Contains(Path.AltDirectorySeparatorChar))
        {
            throw new ArgumentException(
                "The Vault name must be a safe file name without path separators.",
                nameof(name));
        }

        return normalizedName;
    }

    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

    private static bool ArePathsEqual(string first, string second) =>
        string.Equals(first, second, PathComparison);

    private void CleanupExpiredSessions()
    {
        lock (_sync)
        {
            ValidateRegisteredSessionsUnsafe();
            CleanupExpiredSessionsUnsafe();
        }
    }

    private void ValidateRegisteredSessionsUnsafe()
    {
        foreach (var (sessionId, group) in _sessions.ToArray())
        {
            foreach (var (vaultName, session) in group.Vaults.ToArray())
            {
                ValidateRegisteredSessionUnsafe(group, vaultName, session);
            }

            if (group.Vaults.Count == 0)
            {
                _sessions.TryRemove(sessionId, out _);
            }
        }
    }

    private bool ValidateRegisteredSessionUnsafe(
        BrowserSessionGroup group,
        string vaultName,
        OpenSession session)
    {
        var stale = !_registrations.TryGetValue(vaultName, out var registration) ||
                    !ArePathsEqual(session.Path, registration.Path);
        if (!stale)
        {
            try
            {
                stale = !session.Provider.ValidateActiveFile();
            }
            catch (Exception exception) when (
                exception is VaultException
                or IOException
                or UnauthorizedAccessException
                or ArgumentException
                or InvalidOperationException)
            {
                stale = true;
            }
        }

        if (stale)
        {
            LockSingleVaultUnsafe(group, vaultName);
        }

        return !stale;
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

    private void LockSessionsForNameUnsafe(string vaultName)
    {
        foreach (var (sessionId, group) in _sessions.ToArray())
        {
            if (group.Vaults.ContainsKey(vaultName))
            {
                LockSingleVaultUnsafe(group, vaultName);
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
                if (ArePathsEqual(session.Path, path))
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

    private sealed record VaultRegistration(
        string Name,
        string Path,
        Guid VaultId);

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

internal sealed class VaultRegistryDocument
{
    public VaultRegistryEntry[]? Registrations { get; set; }
}

internal sealed class VaultRegistryEntry
{
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public Guid VaultId { get; set; }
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
    IReadOnlyList<MediaObject> Media)
{
    /// <summary>
    /// Indicates whether Entries and Media were validated for this snapshot.
    /// False means the provider was busy, not that the Vault has no content.
    /// </summary>
    public bool IsPreviewAvailable { get; init; } = true;
}
