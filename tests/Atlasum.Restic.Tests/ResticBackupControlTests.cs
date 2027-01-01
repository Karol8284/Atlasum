using Atlasum.Application.Backup;
using Atlasum.Infrastructure.Restic;

namespace Atlasum.Restic.Tests;

public sealed class ResticBackupControlTests
{
    [Fact]
    public async Task ControlHost_ShouldExposeStatusPauseResumeAndTrigger()
    {
        var pipeName = "Atlasum.Backup.Control." + Guid.NewGuid().ToString("N");
        var engine = new ControlEngine();
        var job = new BackupJobDefinition(
            Guid.NewGuid(),
            "primary",
            "/synthetic/source",
            new BackupTriggerPolicy());
        var historyDirectory = Path.Combine(
            Path.GetTempPath(),
            "Atlasum.Restic.Tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(historyDirectory);
        var history = new ResticBackupStatusHistory(
            Path.Combine(historyDirectory, "status-history.jsonl"));
        var coordinator = new ResticBackupCoordinator(
            engine,
            [job],
            statusHistory: history);
        var runtime = new ResticBackupRuntime(
            coordinator,
            schedulePollInterval: TimeSpan.FromHours(1));
        var host = new ResticBackupControlHost(
            coordinator,
            runtime,
            engine,
            pipeName);
        var client = new ResticBackupControlClient(pipeName);
        using var cancellation = new CancellationTokenSource();
        var hostTask = host.RunAsync(cancellation.Token);
        var runtimeTask = runtime.RunAsync(cancellation.Token);
        try
        {
            var snapshot = await client.GetSnapshotAsync(cancellation.Token);
            Assert.Equal(BackupJobState.Idle, Assert.Single(snapshot.Jobs).State);

            await client.PauseAsync(
                job.JobId,
                "slower network",
                TimeSpan.FromMinutes(5),
                cancellation.Token);
            snapshot = await client.GetSnapshotAsync(cancellation.Token);
            Assert.Equal(BackupJobState.Paused, Assert.Single(snapshot.Jobs).State);

            await client.ResumeAsync(job.JobId, cancellation.Token);
            await client.TriggerAsync(
                new BackupTriggerContext(BackupTriggerKind.Manual),
                cancellation.Token);
            await engine.WaitForBackupAsync();

            snapshot = await WaitForSnapshotStateAsync(
                client,
                BackupJobState.Complete,
                cancellation.Token);
            Assert.Equal(BackupJobState.Complete, Assert.Single(snapshot.Jobs).State);
            Assert.Contains(
                snapshot.StatusHistory,
                entry =>
                    entry.Status.JobId == job.JobId &&
                    entry.Status.State == BackupJobState.Complete);

            await client.UpdateTriggerPolicyAsync(
                job.JobId,
                new BackupTriggerPolicy(
                    RunOnNetworkConnection: true,
                    AllowedNetworkNames: ["HomeNetwork"],
                    AllowMeteredNetwork: false),
                cancellation.Token);
            snapshot = await client.GetSnapshotAsync(cancellation.Token);
            var policy = Assert.Single(snapshot.Policies);
            Assert.True(policy.Triggers.RunOnNetworkConnection);
            Assert.Equal(["HomeNetwork"], policy.Triggers.AllowedNetworkNames);
        }
        finally
        {
            cancellation.Cancel();
            await runtimeTask;
            await hostTask;
            Directory.Delete(historyDirectory, recursive: true);
        }
    }

    private static async Task<BackupWorkerSnapshot> WaitForSnapshotStateAsync(
        ResticBackupControlClient client,
        BackupJobState expected,
        CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            var snapshot = await client.GetSnapshotAsync(cancellationToken);
            if (Assert.Single(snapshot.Jobs).State == expected)
            {
                return snapshot;
            }

            await Task.Delay(10, cancellationToken);
        }

        throw new TimeoutException(
            $"Backup job did not reach state {expected}.");
    }

    private sealed class ControlEngine : IBackupEngine, IBackupProgressSource
    {
        private readonly TaskCompletionSource _backup = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public event Action<BackupProgress>? ProgressChanged;

        public async Task WaitForBackupAsync() =>
            await _backup.Task.WaitAsync(TimeSpan.FromSeconds(10));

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
            ProgressChanged?.Invoke(new BackupProgress(
                Guid.NewGuid(),
                request.RepositoryId,
                BackupProgressState.Complete,
                BackupProgressDirection.Upload,
                FilesDone: 1,
                BytesDone: 32,
                SnapshotId: "snapshot-1"));
            _backup.TrySetResult();
            return Task.FromResult(new BackupOperationResult(
                BackupOperationState.Complete,
                "snapshot-1"));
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
