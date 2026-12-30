using Atlasum.Vault;

namespace Atlasum.Infrastructure.Vault;

/// <summary>
/// Runtime state reported by the opt-in background auto-backup engine.
/// </summary>
public enum AutoBackupState
{
    Disabled,
    PausedLocked,
    Watching,
    Debouncing,
    BackingUp,
    Incomplete,
    OfflineQueued
}

/// <summary>
/// Result of one background snapshot attempt.
/// </summary>
public sealed record AutoBackupResult(bool Succeeded, IReadOnlyList<string> Problems);

/// <summary>
/// Immutable status snapshot of one auto-backup worker.
/// </summary>
public sealed record AutoBackupStatus(
    Guid MappingId,
    AutoBackupState State,
    int PendingChanges,
    DateTimeOffset? LastSuccessUtc,
    string? LastMessage,
    IReadOnlyList<string> Problems);

/// <summary>
/// Opt-in background backup engine combining FileSystemWatcher, polling fallback,
/// debounce coalescing, temporary-file filtering, and fail-closed Vault session stop.
/// </summary>
public sealed class AutoBackupEngine : IDisposable
{
    private readonly ProjectBackupMapping _mapping;
    private readonly Func<ProjectBackupMapping, CancellationToken, Task<AutoBackupResult>> _executeBackupAsync;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _debounce;
    private readonly TimeSpan _pollingInterval;
    private readonly object _sync = new();
    private readonly CancellationTokenSource _cts = new();

    private FileSystemWatcher? _watcher;
    private Timer? _debounceTimer;
    private Timer? _pollingTimer;
    private AutoBackupState _state = AutoBackupState.Disabled;
    private int _pendingChanges;
    private DateTimeOffset? _lastSuccessUtc;
    private string? _lastMessage;
    private IReadOnlyList<string> _problems = [];
    private bool _isRunningBackup;
    private bool _disposed;

    public AutoBackupEngine(
        ProjectBackupMapping mapping,
        Func<ProjectBackupMapping, CancellationToken, Task<AutoBackupResult>> executeBackupAsync,
        TimeProvider? timeProvider = null,
        TimeSpan? pollingInterval = null)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        ArgumentNullException.ThrowIfNull(executeBackupAsync);
        mapping.Validate();

        _mapping = mapping;
        _executeBackupAsync = executeBackupAsync;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _debounce = TimeSpan.FromSeconds(mapping.DebounceSeconds);
        _pollingInterval = pollingInterval ?? TimeSpan.FromMinutes(3);
    }

    public AutoBackupStatus Status
    {
        get
        {
            lock (_sync)
            {
                return new AutoBackupStatus(
                    _mapping.MappingId,
                    _state,
                    _pendingChanges,
                    _lastSuccessUtc,
                    _lastMessage,
                    _problems);
            }
        }
    }

    /// <summary>
    /// Starts watching only when opt-in AutoBackupEnabled is true and the source directory exists.
    /// </summary>
    public void Start()
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_mapping.AutoBackupEnabled)
            {
                _state = AutoBackupState.Disabled;
                return;
            }

            if (!Directory.Exists(_mapping.SourceFolderPath))
            {
                _state = AutoBackupState.OfflineQueued;
                _lastMessage = "Source folder is currently unavailable.";
                return;
            }

            StopWatchersUnsafe();
            _debounceTimer = new Timer(_ => _ = TriggerBackupAsync(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            _pollingTimer = new Timer(_ => OnPollTick(), null, _pollingInterval, _pollingInterval);

            try
            {
                _watcher = new FileSystemWatcher(_mapping.SourceFolderPath)
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.DirectoryName,
                    EnableRaisingEvents = true
                };
                _watcher.Changed += OnFileSystemEvent;
                _watcher.Created += OnFileSystemEvent;
                _watcher.Deleted += OnFileSystemEvent;
                _watcher.Renamed += OnFileSystemEvent;
                _watcher.Error += (_, _) => NotifyChange(".poll-fallback");
            }
            catch (Exception exception) when (exception is IOException or PlatformNotSupportedException or UnauthorizedAccessException)
            {
                _lastMessage = $"Watcher unavailable, polling fallback active: {exception.Message}";
            }

            _state = AutoBackupState.Watching;
        }
    }

    /// <summary>
    /// Records a detected file change, ignoring excluded or temporary editor files,
    /// and resets the debounce window.
    /// </summary>
    public void NotifyChange(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            return;
        }

        if (relativePath != ".poll-fallback" &&
            ProjectBackupService.IsExcluded(relativePath, _mapping.ExclusionPatterns))
        {
            return;
        }

        lock (_sync)
        {
            if (_disposed || !_mapping.AutoBackupEnabled || _state == AutoBackupState.PausedLocked)
            {
                return;
            }

            _pendingChanges++;
            _state = AutoBackupState.Debouncing;
            _debounceTimer?.Change(_debounce, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>
    /// Immediately pauses watching and clears pending timers (fail-closed on Vault lock).
    /// </summary>
    public void PauseForLock()
    {
        lock (_sync)
        {
            StopWatchersUnsafe();
            _state = AutoBackupState.PausedLocked;
            _lastMessage = "Vault locked — auto-backup paused.";
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _cts.Cancel();
            StopWatchersUnsafe();
            _cts.Dispose();
        }
    }

    private void OnFileSystemEvent(object sender, FileSystemEventArgs e)
    {
        var relative = Path.GetRelativePath(_mapping.SourceFolderPath, e.FullPath);
        NotifyChange(relative);
    }

    private void OnPollTick()
    {
        lock (_sync)
        {
            if (_disposed || !_mapping.AutoBackupEnabled || _state == AutoBackupState.PausedLocked)
            {
                return;
            }
        }

        _ = TriggerBackupAsync();
    }

    private async Task TriggerBackupAsync()
    {
        lock (_sync)
        {
            if (_disposed || _isRunningBackup || _state == AutoBackupState.PausedLocked)
            {
                return;
            }

            _isRunningBackup = true;
            _state = AutoBackupState.BackingUp;
        }

        try
        {
            var result = await _executeBackupAsync(_mapping, _cts.Token);
            lock (_sync)
            {
                if (_disposed || _state == AutoBackupState.PausedLocked)
                {
                    return;
                }

                _problems = result.Problems;
                if (result.Problems.Count > 0)
                {
                    _state = AutoBackupState.Incomplete;
                    _lastMessage = $"Kopia niekompletna: pominięto {result.Problems.Count} plików.";
                }
                else if (result.Succeeded)
                {
                    _pendingChanges = 0;
                    _lastSuccessUtc = _timeProvider.GetUtcNow();
                    _state = AutoBackupState.Watching;
                    _lastMessage = "Backup completed.";
                    _problems = [];
                }
                else
                {
                    _state = AutoBackupState.OfflineQueued;
                    _lastMessage = "Backup queued for retry (offline or transient failure).";
                    _problems = [];
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Expected during Vault lock or shutdown.
        }
        catch (Exception exception)
        {
            lock (_sync)
            {
                if (!_disposed && _state != AutoBackupState.PausedLocked)
                {
                    _state = AutoBackupState.OfflineQueued;
                    _lastMessage = exception.Message;
                    _problems = [];
                }
            }
        }
        finally
        {
            lock (_sync)
            {
                _isRunningBackup = false;
            }
        }
    }

    private void StopWatchersUnsafe()
    {
        if (_watcher is not null)
        {
            _watcher.EnableRaisingEvents = false;
            _watcher.Dispose();
            _watcher = null;
        }

        _debounceTimer?.Dispose();
        _debounceTimer = null;
        _pollingTimer?.Dispose();
        _pollingTimer = null;
    }
}
