using Atlasum.Application.Backup;
using System.Collections.Concurrent;

namespace Atlasum.Infrastructure.Restic;

public sealed class ResticBackupCoordinator
{
    private readonly IBackupEngine _engine;
    private readonly TimeProvider _timeProvider;
    private readonly ConcurrentDictionary<Guid, BackupJobDefinition> _jobs;
    private readonly ConcurrentDictionary<Guid, BackupJobStatus> _statuses;
    private readonly Dictionary<Guid, DateTimeOffset> _lastScheduleMinute = [];
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _runningCancellations = [];
    private readonly object _statusSync = new();
    private readonly SemaphoreSlim _triggerGate = new(1, 1);
    private readonly IResticBackupVerificationService? _verificationService;
    private readonly ResticBackupStatusHistory? _statusHistory;

    public ResticBackupCoordinator(
        IBackupEngine engine,
        IEnumerable<BackupJobDefinition> jobs,
        TimeProvider? timeProvider = null,
        IResticBackupVerificationService? verificationService = null,
        ResticBackupStatusHistory? statusHistory = null)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        ArgumentNullException.ThrowIfNull(jobs);
        _timeProvider = timeProvider ?? TimeProvider.System;
        _verificationService = verificationService;
        _statusHistory = statusHistory;
        var jobList = jobs.ToList();
        if (jobList.Select(job => job.JobId).Distinct().Count() != jobList.Count)
        {
            throw new ArgumentException(
                "Backup job identifiers must be unique.",
                nameof(jobs));
        }

        foreach (var job in jobList)
        {
            Validate(job);
        }

        _jobs = new ConcurrentDictionary<Guid, BackupJobDefinition>(
            jobList.ToDictionary(job => job.JobId));
        _statuses = new ConcurrentDictionary<Guid, BackupJobStatus>(
            jobList.ToDictionary(
                job => job.JobId,
                job => RestoreStatus(job.JobId, _timeProvider.GetUtcNow())));
    }

    public event Action<BackupJobStatus>? StatusChanged;

    public IReadOnlyList<BackupJobStatus> GetStatuses() =>
        _statuses.Values
            .OrderBy(status => status.JobId)
            .ToArray();

    public IReadOnlyList<BackupJobStatusHistoryEntry> GetStatusHistory() =>
        _statusHistory?.GetEntries() ?? [];

    public IReadOnlyList<BackupWorkerJobPolicy> GetPolicies() =>
        _jobs.Values
            .OrderBy(job => job.DisplayName ?? job.JobId.ToString())
            .Select(job => new BackupWorkerJobPolicy(
                job.JobId,
                job.DisplayName ?? job.JobId.ToString(),
                job.RepositoryId,
                job.Triggers,
                job.ProtectionSetId,
                job.Classification,
                job.SourceMedium,
                job.RepositoryMedium,
                job.IsRepositoryOffsite,
                job.RepositoryDisplayLocation))
            .ToArray();

    public void UpdateTriggerPolicy(
        Guid jobId,
        BackupTriggerPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        if (!_jobs.TryGetValue(jobId, out var job))
        {
            throw new KeyNotFoundException($"Backup job '{jobId}' does not exist.");
        }

        Validate(job with { Triggers = policy });
        _jobs[jobId] = job with { Triggers = policy };
    }

    public async Task<BackupVerificationResult> VerifyJobLatestAsync(
        Guid jobId,
        CancellationToken cancellationToken = default)
    {
        if (_verificationService is null)
        {
            throw new InvalidOperationException(
                "Backup verification is not configured for this worker.");
        }

        if (!_jobs.TryGetValue(jobId, out var job))
        {
            throw new KeyNotFoundException($"Backup job '{jobId}' does not exist.");
        }

        var result = await _verificationService.VerifyLatestAsync(
            job.RepositoryId,
            job.SourcePath,
            cancellationToken);
        SetStatus(_statuses[jobId] with
        {
            LastVerificationAtUtc = _timeProvider.GetUtcNow(),
            LastVerificationSucceeded = result.IsProtected,
            LastVerificationErrors = result.Errors,
            State = result.IsProtected
                ? _statuses[jobId].State
                : BackupJobState.Failed,
            LastError = result.IsProtected
                ? _statuses[jobId].LastError
                : $"Restore verification failed: {result.Errors.Count} problem(s)."
        });
        return result;
    }

    public async Task<IReadOnlyList<BackupVerificationResult>> RunDueVerificationsAsync(
        CancellationToken cancellationToken = default)
    {
        if (_verificationService is null)
        {
            return [];
        }

        var results = new List<BackupVerificationResult>();
        var now = _timeProvider.GetUtcNow();
        foreach (var job in _jobs.Values)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var policy = job.Triggers;
            var status = _statuses[job.JobId];
            if (policy.VerificationInterval is not { } interval ||
                interval <= TimeSpan.Zero ||
                status.State is BackupJobState.Running or BackupJobState.Paused ||
                (status.LastVerificationAtUtc is { } last &&
                 now - last < interval))
            {
                continue;
            }

            results.Add(await VerifyJobLatestAsync(
                job.JobId,
                cancellationToken));
        }

        return results;
    }

    public void Pause(
        Guid jobId,
        string reason,
        TimeSpan? duration = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        if (!_statuses.TryGetValue(jobId, out var status))
        {
            throw new KeyNotFoundException($"Backup job '{jobId}' does not exist.");
        }

        if (status.State == BackupJobState.Running &&
            _runningCancellations.TryGetValue(jobId, out var runningCancellation))
        {
            runningCancellation.Cancel();
        }

        var now = _timeProvider.GetUtcNow();
        SetStatus(status with
        {
            State = BackupJobState.Paused,
            PausedUntilUtc = duration is null ? null : now.Add(duration.Value),
            PauseReason = reason
        });
    }

    public void Resume(Guid jobId)
    {
        if (!_statuses.TryGetValue(jobId, out var status))
        {
            throw new KeyNotFoundException($"Backup job '{jobId}' does not exist.");
        }

        SetStatus(status with
        {
            State = BackupJobState.Idle,
            PausedUntilUtc = null,
            PauseReason = null
        });
    }

    public async Task<IReadOnlyList<BackupCoordinatorResult>> HandleTriggerAsync(
        BackupTriggerContext trigger,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(trigger);
        await _triggerGate.WaitAsync(cancellationToken);
        try
        {
            var now = _timeProvider.GetUtcNow();
            var results = new List<BackupCoordinatorResult>();
            foreach (var job in _jobs.Values)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var status = _statuses[job.JobId];
                ResumeExpiredPause(job.JobId, status, now);
                status = _statuses[job.JobId];
                var blockedReason = GetBlockedReason(job, status, trigger, now);
                if (blockedReason is not null)
                {
                    results.Add(new BackupCoordinatorResult(
                        job.JobId,
                        false,
                        status.State,
                        blockedReason));
                    continue;
                }

                SetStatus(status with
                {
                    State = BackupJobState.Running,
                    LastTrigger = trigger.Kind,
                    LastStartedAtUtc = now,
                    LastError = null
                });
                RecordScheduleMinute(job.JobId, trigger.Kind, now);
                using var jobCancellation = CancellationTokenSource.CreateLinkedTokenSource(
                    cancellationToken);
                _runningCancellations[job.JobId] = jobCancellation;
                try
                {
                    var operation = await _engine.BackupAsync(
                        new BackupRequest(
                            job.RepositoryId,
                            job.SourcePath,
                            job.ExclusionPatterns),
                        jobCancellation.Token);
                    var completedState = operation.State == BackupOperationState.Complete
                        ? BackupJobState.Complete
                        : BackupJobState.Failed;
                    SetStatus(new BackupJobStatus(
                        job.JobId,
                        completedState,
                        trigger.Kind,
                        now,
                        _timeProvider.GetUtcNow(),
                        LastError: operation.State switch
                        {
                            BackupOperationState.Complete => null,
                            BackupOperationState.Incomplete =>
                                $"Backup incomplete: {operation.Problems.Count} problem(s).",
                            BackupOperationState.Cancelled => "Backup was cancelled.",
                            _ => operation.FailureReason.ToString()
                        },
                        LastSnapshotId: operation.SnapshotId));
                    results.Add(new BackupCoordinatorResult(
                        job.JobId,
                        true,
                        completedState,
                        OperationResult: operation));
                }
                catch (OperationCanceledException) when (
                    jobCancellation.IsCancellationRequested &&
                    !cancellationToken.IsCancellationRequested)
                {
                    SetStatus(_statuses[job.JobId] with
                    {
                        State = BackupJobState.Paused,
                        LastCompletedAtUtc = _timeProvider.GetUtcNow(),
                        LastError = "Backup cancelled and paused by the user."
                    });
                    results.Add(new BackupCoordinatorResult(
                        job.JobId,
                        true,
                        BackupJobState.Paused,
                        "Backup cancelled and paused by the user."));
                    continue;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    SetStatus(_statuses[job.JobId] with
                    {
                        State = BackupJobState.Failed,
                        LastCompletedAtUtc = _timeProvider.GetUtcNow(),
                        LastError = "Backup was cancelled."
                    });
                    throw;
                }
                catch (Exception exception) when (
                    exception is IOException
                    or InvalidOperationException
                    or KeyNotFoundException)
                {
                    SetStatus(_statuses[job.JobId] with
                    {
                        State = BackupJobState.Failed,
                        LastCompletedAtUtc = _timeProvider.GetUtcNow(),
                        LastError = exception.Message
                    });
                    results.Add(new BackupCoordinatorResult(
                        job.JobId,
                        true,
                        BackupJobState.Failed,
                        exception.Message));
                }
                finally
                {
                    _runningCancellations.TryRemove(
                        job.JobId,
                        out _);
                }
            }

            return results;
        }
        finally
        {
            _triggerGate.Release();
        }
    }

    private string? GetBlockedReason(
        BackupJobDefinition job,
        BackupJobStatus status,
        BackupTriggerContext trigger,
        DateTimeOffset now)
    {
        if (trigger.JobId is Guid requestedJobId &&
            requestedJobId != job.JobId)
        {
            return "Trigger targets another job.";
        }

        if (status.State == BackupJobState.Running)
        {
            return "A backup is already running.";
        }

        if (status.State == BackupJobState.Paused)
        {
            return status.PauseReason ?? "The backup is paused.";
        }

        if (!IsTriggerEnabled(job.Triggers, trigger, status, now))
        {
            return $"Trigger '{trigger.Kind}' is not due for this job.";
        }

        if (trigger.Kind != BackupTriggerKind.Shutdown &&
            !trigger.IsNetworkConnected)
        {
            return "No network is connected.";
        }

        if (!job.Triggers.AllowMeteredNetwork && trigger.IsMeteredNetwork)
        {
            return "The current network is metered.";
        }

        if (job.Triggers.AllowedNetworkNames.Count > 0 &&
            !job.Triggers.AllowedNetworkNames.Contains(
                trigger.NetworkName ?? string.Empty,
                StringComparer.OrdinalIgnoreCase))
        {
            return "The current network is not on the allowed list.";
        }

        if (job.Triggers.AllowedDeviceIds.Count > 0 &&
            !trigger.ConnectedDeviceIds.Any(deviceId =>
                job.Triggers.AllowedDeviceIds.Contains(
                    deviceId,
                    StringComparer.OrdinalIgnoreCase)))
        {
            return "No approved connected device is available.";
        }

        return null;
    }

    private bool IsTriggerEnabled(
        BackupTriggerPolicy policy,
        BackupTriggerContext trigger,
        BackupJobStatus status,
        DateTimeOffset now)
    {
        return trigger.Kind switch
        {
            BackupTriggerKind.Manual => true,
            BackupTriggerKind.Startup => policy.RunOnStartup,
            BackupTriggerKind.Shutdown => policy.RunOnShutdown,
            BackupTriggerKind.NetworkConnected => policy.RunOnNetworkConnection,
            BackupTriggerKind.DeviceConnected => policy.RunOnDeviceConnection,
            BackupTriggerKind.ScheduleTick =>
                IsIntervalDue(policy, status, now) ||
                IsDailyTimeDue(policy, status, now),
            _ => false
        };
    }

    private static bool IsIntervalDue(
        BackupTriggerPolicy policy,
        BackupJobStatus status,
        DateTimeOffset now) =>
        policy.Interval is { } interval &&
        (status.LastStartedAtUtc is null ||
         now - status.LastStartedAtUtc.Value >= interval);

    private bool IsDailyTimeDue(
        BackupTriggerPolicy policy,
        BackupJobStatus status,
        DateTimeOffset now)
    {
        if (policy.DailyLocalTimes.Count == 0)
        {
            return false;
        }

        var localTime = now.ToLocalTime().TimeOfDay;
        var due = policy.DailyLocalTimes.Any(scheduled =>
            localTime >= scheduled.ToTimeSpan() &&
            localTime < scheduled.ToTimeSpan().Add(TimeSpan.FromMinutes(1)));
        if (!due)
        {
            return false;
        }

        var localNow = now.ToLocalTime();
        var minute = new DateTimeOffset(
            localNow.Year,
            localNow.Month,
            localNow.Day,
            localNow.Hour,
            localNow.Minute,
            0,
            localNow.Offset);
        return !_lastScheduleMinute.TryGetValue(status.JobId, out var last) ||
               last != minute;
    }

    private void RecordScheduleMinute(
        Guid jobId,
        BackupTriggerKind trigger,
        DateTimeOffset now)
    {
        if (trigger == BackupTriggerKind.ScheduleTick)
        {
            var localNow = now.ToLocalTime();
            _lastScheduleMinute[jobId] = new DateTimeOffset(
                localNow.Year,
                localNow.Month,
                localNow.Day,
                localNow.Hour,
                localNow.Minute,
                0,
                localNow.Offset);
        }
    }

    private void ResumeExpiredPause(
        Guid jobId,
        BackupJobStatus status,
        DateTimeOffset now)
    {
        if (status.State == BackupJobState.Paused &&
            status.PausedUntilUtc is { } until &&
            now >= until)
        {
            SetStatus(status with
            {
                State = BackupJobState.Idle,
                PausedUntilUtc = null,
                PauseReason = null
            });
        }
    }

    private void SetStatus(BackupJobStatus status)
    {
        lock (_statusSync)
        {
            _statusHistory?.Append(status, _timeProvider.GetUtcNow());
            _statuses[status.JobId] = status;
        }

        StatusChanged?.Invoke(status);
    }

    private BackupJobStatus RestoreStatus(Guid jobId, DateTimeOffset now)
    {
        var persisted = _statusHistory?.GetLatest(jobId);
        if (persisted is null)
        {
            return new BackupJobStatus(jobId, BackupJobState.Idle);
        }

        if (persisted.State != BackupJobState.Running)
        {
            return persisted;
        }

        var recovered = persisted with
        {
            State = BackupJobState.Failed,
            LastCompletedAtUtc = now,
            LastError =
                "The backup worker restarted while this job was running; the prior result is unknown."
        };
        _statusHistory!.Append(recovered, now);
        return recovered;
    }

    private static void Validate(BackupJobDefinition job)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (job.JobId == Guid.Empty)
        {
            throw new ArgumentException("JobId cannot be empty.", nameof(job));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(job.RepositoryId);
        ArgumentException.ThrowIfNullOrWhiteSpace(job.SourcePath);
        if (job.Triggers.Interval is { } interval && interval <= TimeSpan.Zero)
        {
            throw new ArgumentException("The backup interval must be positive.", nameof(job));
        }

        if (job.Triggers.VerificationInterval is { } verificationInterval &&
            verificationInterval <= TimeSpan.Zero)
        {
            throw new ArgumentException(
                "The verification interval must be positive.",
                nameof(job));
        }
    }
}
