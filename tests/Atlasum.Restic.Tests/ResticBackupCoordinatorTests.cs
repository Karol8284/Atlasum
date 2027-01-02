using Atlasum.Application.Backup;
using Atlasum.Infrastructure.Restic;

namespace Atlasum.Restic.Tests;

public sealed class ResticBackupCoordinatorTests
{
    [Fact]
    public async Task StartupAndManual_ShouldRespectPauseAndResume()
    {
        var time = new FixedTimeProvider(
            new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
        var engine = new RecordingBackupEngine();
        var job = CreateJob(new BackupTriggerPolicy(RunOnStartup: true));
        var coordinator = new ResticBackupCoordinator(engine, [job], time);

        var startup = await coordinator.HandleTriggerAsync(
            new BackupTriggerContext(BackupTriggerKind.Startup));
        coordinator.Pause(job.JobId, "Internet is slow", TimeSpan.FromMinutes(30));
        var paused = await coordinator.HandleTriggerAsync(
            new BackupTriggerContext(BackupTriggerKind.Manual));
        coordinator.Resume(job.JobId);
        var manual = await coordinator.HandleTriggerAsync(
            new BackupTriggerContext(BackupTriggerKind.Manual));

        Assert.True(Assert.Single(startup).Started);
        Assert.False(Assert.Single(paused).Started);
        Assert.Equal("Internet is slow", Assert.Single(paused).Reason);
        Assert.True(Assert.Single(manual).Started);
        Assert.Equal(2, engine.BackupCalls);
    }

    [Fact]
    public async Task NetworkAndDeviceTrigger_ShouldRequireApprovedConditions()
    {
        var engine = new RecordingBackupEngine();
        var job = CreateJob(new BackupTriggerPolicy(
            RunOnNetworkConnection: true,
            RunOnDeviceConnection: true,
            AllowedNetworkNames: ["Home"],
            AllowedDeviceIds: ["nas-via-bluetooth"]));
        var coordinator = new ResticBackupCoordinator(engine, [job]);

        var metered = await coordinator.HandleTriggerAsync(
            new BackupTriggerContext(
                BackupTriggerKind.NetworkConnected,
                IsMeteredNetwork: true,
                NetworkName: "Home",
                ConnectedDeviceIds: ["nas-via-bluetooth"]));
        var wrongNetwork = await coordinator.HandleTriggerAsync(
            new BackupTriggerContext(
                BackupTriggerKind.NetworkConnected,
                NetworkName: "Office",
                ConnectedDeviceIds: ["nas-via-bluetooth"]));
        var approved = await coordinator.HandleTriggerAsync(
            new BackupTriggerContext(
                BackupTriggerKind.DeviceConnected,
                NetworkName: "Home",
                ConnectedDeviceIds: ["nas-via-bluetooth"]));

        Assert.Equal("The current network is metered.", Assert.Single(metered).Reason);
        Assert.Equal("The current network is not on the allowed list.", Assert.Single(wrongNetwork).Reason);
        Assert.True(Assert.Single(approved).Started);
        Assert.Equal(1, engine.BackupCalls);
    }

    [Fact]
    public async Task ScheduleTick_ShouldRunDailyTimeOnlyOncePerMinute()
    {
        var time = new FixedTimeProvider(
            new DateTimeOffset(2026, 1, 1, 2, 0, 30, TimeSpan.Zero));
        var engine = new RecordingBackupEngine();
        var job = CreateJob(new BackupTriggerPolicy(
            DailyLocalTimes: [new TimeOnly(2, 0)]));
        var coordinator = new ResticBackupCoordinator(engine, [job], time);

        var first = await coordinator.HandleTriggerAsync(
            new BackupTriggerContext(BackupTriggerKind.ScheduleTick));
        var duplicate = await coordinator.HandleTriggerAsync(
            new BackupTriggerContext(BackupTriggerKind.ScheduleTick));

        Assert.True(Assert.Single(first).Started);
        Assert.False(Assert.Single(duplicate).Started);
        Assert.Equal(1, engine.BackupCalls);
    }

    [Fact]
    public async Task ManualTrigger_ShouldRunOnlyRequestedJob()
    {
        var engine = new RecordingBackupEngine();
        var first = CreateJob(new BackupTriggerPolicy());
        var second = CreateJob(new BackupTriggerPolicy());
        var coordinator = new ResticBackupCoordinator(engine, [first, second]);

        var results = await coordinator.HandleTriggerAsync(
            new BackupTriggerContext(
                BackupTriggerKind.Manual,
                JobId: first.JobId));

        Assert.Single(results, result => result.Started);
        Assert.Contains(
            results,
            result => result.JobId == second.JobId &&
                      !result.Started &&
                      result.Reason == "Trigger targets another job.");
        Assert.Equal(1, engine.BackupCalls);
    }

    [Fact]
    public async Task Pause_ShouldCancelRunningBackupAndKeepJobPaused()
    {
        var engine = new BlockingBackupEngine();
        var job = CreateJob(new BackupTriggerPolicy());
        var coordinator = new ResticBackupCoordinator(engine, [job]);

        var running = coordinator.HandleTriggerAsync(
            new BackupTriggerContext(BackupTriggerKind.Manual));
        await engine.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        coordinator.Pause(job.JobId, "internet is too slow");
        var result = Assert.Single(await running);

        Assert.True(result.Started);
        Assert.Equal(BackupJobState.Paused, result.State);
        Assert.Equal(BackupJobState.Paused, Assert.Single(coordinator.GetStatuses()).State);
    }

    [Fact]
    public async Task RunDueVerifications_ShouldRespectIntervalAndMarkFailedState()
    {
        var engine = new RecordingBackupEngine();
        var verification = new RecordingVerificationService();
        var job = CreateJob(new BackupTriggerPolicy(
            VerificationInterval: TimeSpan.FromDays(7)));
        var coordinator = new ResticBackupCoordinator(
            engine,
            [job],
            verificationService: verification);

        var first = await coordinator.RunDueVerificationsAsync();
        var second = await coordinator.RunDueVerificationsAsync();

        Assert.Single(first);
        Assert.Empty(second);
        Assert.Equal(1, verification.Calls);
        Assert.Equal(
            BackupJobState.Failed,
            Assert.Single(coordinator.GetStatuses()).State);
    }

    [Fact]
    public async Task Status_history_survives_coordinator_restart()
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "Atlasum.Restic.Tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var historyPath = Path.Combine(directory, "status-history.jsonl");
        var history = new ResticBackupStatusHistory(historyPath);
        var engine = new RecordingBackupEngine();
        var job = CreateJob(new BackupTriggerPolicy());

        try
        {
            var firstCoordinator = new ResticBackupCoordinator(
                engine,
                [job],
                statusHistory: history);
            await firstCoordinator.HandleTriggerAsync(
                new BackupTriggerContext(BackupTriggerKind.Manual));

            var restartedHistory = new ResticBackupStatusHistory(historyPath);
            var restarted = new ResticBackupCoordinator(
                engine,
                [job],
                statusHistory: restartedHistory);

            Assert.Equal(
                BackupJobState.Complete,
                Assert.Single(restarted.GetStatuses()).State);
            Assert.Contains(
                restarted.GetStatusHistory(),
                entry => entry.Status.State == BackupJobState.Complete);
            Assert.NotEmpty(File.ReadAllLines(historyPath));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Concurrent_status_updates_keep_latest_history_in_sync_with_status()
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "Atlasum.Restic.Tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var historyPath = Path.Combine(directory, "status-history.jsonl");
        try
        {
            var job = CreateJob(new BackupTriggerPolicy());
            var history = new ResticBackupStatusHistory(historyPath);
            var coordinator = new ResticBackupCoordinator(
                new RecordingBackupEngine(),
                [job],
                statusHistory: history);
            using var start = new ManualResetEventSlim();
            var updates = Enumerable.Range(0, 128)
                .Select(index => Task.Run(() =>
                {
                    start.Wait();
                    coordinator.Pause(
                        job.JobId,
                        $"pause-{index}",
                        TimeSpan.FromSeconds(index + 1));
                }))
                .ToArray();

            start.Set();
            await Task.WhenAll(updates);

            Assert.Equal(
                Assert.Single(coordinator.GetStatuses()),
                history.GetLatest(job.JobId));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Running_status_is_recovered_as_failed_after_restart()
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "Atlasum.Restic.Tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var historyPath = Path.Combine(directory, "status-history.jsonl");
        var history = new ResticBackupStatusHistory(historyPath);
        var job = CreateJob(new BackupTriggerPolicy());
        try
        {
            history.Append(
                new BackupJobStatus(job.JobId, BackupJobState.Running),
                DateTimeOffset.UtcNow);

            var coordinator = new ResticBackupCoordinator(
                new RecordingBackupEngine(),
                [job],
                statusHistory: new ResticBackupStatusHistory(historyPath));

            var status = Assert.Single(coordinator.GetStatuses());
            Assert.Equal(BackupJobState.Failed, status.State);
            Assert.Contains("restarted", status.LastError, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Latest_history_status_uses_append_order_for_equal_timestamps()
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "Atlasum.Restic.Tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var history = new ResticBackupStatusHistory(
                Path.Combine(directory, "status-history.jsonl"));
            var jobId = Guid.NewGuid();
            var timestamp = DateTimeOffset.Parse("2027-01-01T00:00:00Z");
            history.Append(
                new BackupJobStatus(jobId, BackupJobState.Running),
                timestamp);
            history.Append(
                new BackupJobStatus(jobId, BackupJobState.Complete),
                timestamp);

            Assert.Equal(
                BackupJobState.Complete,
                history.GetLatest(jobId)?.State);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Status_history_fails_closed_on_corrupt_line()
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "Atlasum.Restic.Tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var historyPath = Path.Combine(directory, "status-history.jsonl");
        try
        {
            File.WriteAllText(historyPath, "{\"not\":\"valid\"}" + Environment.NewLine);

            Assert.Throws<InvalidDataException>(
                () => new ResticBackupStatusHistory(historyPath));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData(",\"state\":999")]
    [InlineData(",\"state\":0")]
    [InlineData(",\"state\":\"999\"")]
    [InlineData(",\"state\":\"0\"")]
    [InlineData(",\"state\":\"Unknown\"")]
    public void Status_history_rejects_missing_or_invalid_state(string stateProperty)
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "Atlasum.Restic.Tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var historyPath = Path.Combine(directory, "status-history.jsonl");
        try
        {
            File.WriteAllText(
                historyPath,
                "{\"recordedAtUtc\":\"2027-01-01T00:00:00Z\",\"status\":{\"jobId\":\"" +
                Guid.NewGuid() + "\"" + stateProperty + "}}");

            Assert.Throws<InvalidDataException>(
                () => new ResticBackupStatusHistory(historyPath));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static BackupJobDefinition CreateJob(BackupTriggerPolicy policy) =>
        new(
            Guid.NewGuid(),
            "primary",
            "/synthetic/source",
            policy,
            [".git"]);

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private sealed class RecordingBackupEngine : IBackupEngine
    {
        public int BackupCalls { get; private set; }

        public Task<BackupOperationResult> InitializeRepositoryAsync(
            string repositoryId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new BackupOperationResult(BackupOperationState.Complete));

        public Task<BackupOperationResult> CheckRepositoryAsync(
            string repositoryId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new BackupOperationResult(BackupOperationState.Complete));

        public Task<BackupRetentionPlan> PreviewRetentionAsync(
            string repositoryId,
            BackupRetentionPolicy policy,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new BackupRetentionPlan([], []));

        public Task<BackupOperationResult> ApplyRetentionAsync(
            string repositoryId,
            BackupRetentionPolicy policy,
            IReadOnlyList<string> approvedSnapshotIdsToRemove,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new BackupOperationResult(BackupOperationState.Complete));

        public Task<BackupOperationResult> BackupAsync(
            BackupRequest request,
            CancellationToken cancellationToken = default)
        {
            BackupCalls++;
            return Task.FromResult(new BackupOperationResult(
                BackupOperationState.Complete,
                "snapshot-" + BackupCalls));
        }

        public Task<IReadOnlyList<BackupSnapshot>> ListSnapshotsAsync(
            string repositoryId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<BackupSnapshot>>([]);

        public Task<BackupOperationResult> RestoreAsync(
            RestoreRequest request,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new BackupOperationResult(BackupOperationState.Complete));
    }

    private sealed class BlockingBackupEngine : IBackupEngine
    {
        public TaskCompletionSource Started { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<BackupOperationResult> InitializeRepositoryAsync(
            string repositoryId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new BackupOperationResult(BackupOperationState.Complete));

        public Task<BackupOperationResult> CheckRepositoryAsync(
            string repositoryId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new BackupOperationResult(BackupOperationState.Complete));

        public Task<BackupRetentionPlan> PreviewRetentionAsync(
            string repositoryId,
            BackupRetentionPolicy policy,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new BackupRetentionPlan([], []));

        public Task<BackupOperationResult> ApplyRetentionAsync(
            string repositoryId,
            BackupRetentionPolicy policy,
            IReadOnlyList<string> approvedSnapshotIdsToRemove,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new BackupOperationResult(BackupOperationState.Complete));

        public async Task<BackupOperationResult> BackupAsync(
            BackupRequest request,
            CancellationToken cancellationToken = default)
        {
            Started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return new BackupOperationResult(BackupOperationState.Cancelled);
        }

        public Task<IReadOnlyList<BackupSnapshot>> ListSnapshotsAsync(
            string repositoryId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<BackupSnapshot>>([]);

        public Task<BackupOperationResult> RestoreAsync(
            RestoreRequest request,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new BackupOperationResult(BackupOperationState.Complete));
    }

    private sealed class RecordingVerificationService : IResticBackupVerificationService
    {
        public int Calls { get; private set; }

        public Task<BackupVerificationResult> VerifyLatestAsync(
            string repositoryId,
            string sourcePath,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(new BackupVerificationResult(
                false,
                "snapshot-1",
                0,
                0,
                ["synthetic failure"]));
        }
    }
}
