using Atlasum.Application.Backup;
using Atlasum.Infrastructure.Restic;

namespace Atlasum.Restic.Tests;

public sealed class ResticBackupRuntimeTests
{
    [Fact]
    public async Task RunAsync_ShouldHandleStartupQueuedTriggerAndShutdown()
    {
        var engine = new RecordingBackupEngine();
        var job = new BackupJobDefinition(
            Guid.NewGuid(),
            "primary",
            "/synthetic/source",
            new BackupTriggerPolicy(
                RunOnStartup: true,
                RunOnShutdown: true,
                RunOnDeviceConnection: true,
                AllowedNetworkNames: ["HomeNetwork"],
                AllowedDeviceIds: ["backup-disk"]),
            ["*.tmp"]);
        var coordinator = new ResticBackupCoordinator(engine, [job]);
        var runtime = new ResticBackupRuntime(
            coordinator,
            schedulePollInterval: TimeSpan.FromHours(1),
            contextFactory: kind => new BackupTriggerContext(
                kind,
                IsMeteredNetwork: false,
                NetworkName: "HomeNetwork",
                ConnectedDeviceIds: ["backup-disk"]));
        using var cancellation = new CancellationTokenSource();

        var run = runtime.RunAsync(cancellation.Token);
        await engine.WaitForBackupCountAsync(1);
        await runtime.EnqueueAsync(
            new BackupTriggerContext(
                BackupTriggerKind.DeviceConnected,
                NetworkName: "HomeNetwork",
                ConnectedDeviceIds: ["backup-disk"]),
            cancellation.Token);
        await engine.WaitForBackupCountAsync(2);
        cancellation.Cancel();
        await run;

        Assert.Equal(3, engine.BackupCalls);
    }

    private sealed class RecordingBackupEngine : IBackupEngine
    {
        private readonly object _sync = new();
        private readonly List<TaskCompletionSource> _waiters = [];

        public int BackupCalls
        {
            get
            {
                lock (_sync)
                {
                    return _backupCalls;
                }
            }
        }

        private int _backupCalls;

        public async Task WaitForBackupCountAsync(int count)
        {
            TaskCompletionSource waiter;
            lock (_sync)
            {
                if (_backupCalls >= count)
                {
                    return;
                }

                waiter = new TaskCompletionSource(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                _waiters.Add(waiter);
            }

            await waiter.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }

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
            lock (_sync)
            {
                _backupCalls++;
                foreach (var waiter in _waiters.Where(waiter => !waiter.Task.IsCompleted))
                {
                    waiter.TrySetResult();
                }
            }

            return Task.FromResult(new BackupOperationResult(
                BackupOperationState.Complete,
                "snapshot-" + _backupCalls));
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
}
