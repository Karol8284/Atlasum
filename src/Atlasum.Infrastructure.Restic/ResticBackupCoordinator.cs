using Atlasum.Application.Backup;

namespace Atlasum.Infrastructure.Restic;

public sealed class ResticBackupCoordinator
{
    private readonly IBackupEngine _engine;
    private readonly TimeProvider _timeProvider;
    private readonly IReadOnlyList<BackupJobDefinition> _jobs;
    private readonly Dictionary<Guid, BackupJobStatus> _statuses;
    private readonly Dictionary<Guid, DateTimeOffset> _lastScheduleMinute = [];
    private readonly SemaphoreSlim _triggerGate = new(1, 1);

    public ResticBackupCoordinator(
        IBackupEngine engine,
        IEnumerable<BackupJobDefinition> jobs,
        TimeProvider? timeProvider = null)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        ArgumentNullException.ThrowIfNull(jobs);
        _timeProvider = timeProvider ?? TimeProvider.System;
        _jobs = jobs.ToArray();
        if (_jobs.Select(job => job.JobId).Distinct().Count() != _jobs.Count)
        {
            throw new ArgumentException(
                "Backup job identifiers must be unique.",
                nameof(jobs));
        }

        foreach (var job in _jobs)
        {
            Validate(job);
        }

        _statuses = _jobs.ToDictionary(
            job => job.JobId,
            job => new BackupJobStatus(job.JobId, BackupJobState.Idle));
    }

    public event Action<BackupJobStatus>? StatusChanged;

    public IReadOnlyList<BackupJobStatus> GetStatuses() =>
        _statuses.Values
            .OrderBy(status => status.JobId)
            .ToArray();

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

        if (status.State == BackupJobState.Running)
        {
            throw new InvalidOperationException(
                "A running backup must be cancelled through its operation token before pausing the job.");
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
            foreach (var job in _jobs)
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
                try
                {
                    var operation = await _engine.BackupAsync(
                        new BackupRequest(
                            job.RepositoryId,
                            job.SourcePath,
                            job.ExclusionPatterns),
                        cancellationToken);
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
        _statuses[status.JobId] = status;
        StatusChanged?.Invoke(status);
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
    }
}
