namespace Atlasum.Application.Backup;

public interface IBackupEngine
{
    Task<BackupOperationResult> InitializeRepositoryAsync(
        string repositoryId,
        CancellationToken cancellationToken = default);

    Task<BackupOperationResult> CheckRepositoryAsync(
        string repositoryId,
        CancellationToken cancellationToken = default);

    Task<BackupRetentionPlan> PreviewRetentionAsync(
        string repositoryId,
        BackupRetentionPolicy policy,
        CancellationToken cancellationToken = default);

    Task<BackupOperationResult> ApplyRetentionAsync(
        string repositoryId,
        BackupRetentionPolicy policy,
        IReadOnlyList<string> approvedSnapshotIdsToRemove,
        CancellationToken cancellationToken = default);

    Task<BackupOperationResult> BackupAsync(
        BackupRequest request,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<BackupSnapshot>> ListSnapshotsAsync(
        string repositoryId,
        CancellationToken cancellationToken = default);

    Task<BackupOperationResult> RestoreAsync(
        RestoreRequest request,
        CancellationToken cancellationToken = default);
}

public interface IBackupProgressSource
{
    event Action<BackupProgress>? ProgressChanged;
}

public enum BackupProgressState
{
    Running,
    Complete,
    Incomplete,
    Failed,
    Cancelled
}

public enum BackupProgressDirection
{
    Upload,
    Download
}

public sealed record BackupProgress(
    Guid OperationId,
    string RepositoryId,
    BackupProgressState State,
    BackupProgressDirection Direction,
    long TotalFiles = 0,
    long FilesDone = 0,
    long TotalBytes = 0,
    long BytesDone = 0,
    IReadOnlyList<string>? CurrentFiles = null,
    string? SnapshotId = null)
{
    public IReadOnlyList<string> CurrentFiles { get; init; } = CurrentFiles ?? [];
}

public sealed record BackupRequest(
    string RepositoryId,
    string SourcePath,
    IReadOnlyList<string>? ExcludePatterns = null,
    bool UseFileSystemSnapshot = false);

public sealed record RestoreRequest(
    string RepositoryId,
    string SnapshotId,
    string SourceSubdirectory,
    string DestinationPath);

public sealed record BackupSnapshot(
    string Id,
    string ShortId,
    DateTimeOffset CreatedAtUtc,
    string HostName,
    IReadOnlyList<string> Paths);

public sealed record BackupRetentionPolicy(
    int? KeepLast = null,
    int? KeepHourly = null,
    int? KeepDaily = null,
    int? KeepWeekly = null,
    int? KeepMonthly = null,
    int? KeepYearly = null);

public sealed record BackupRetentionPlan(
    IReadOnlyList<string> SnapshotsToKeep,
    IReadOnlyList<string> SnapshotsToRemove);

public enum BackupOperationState
{
    Complete,
    Incomplete,
    Failed,
    Cancelled
}

public enum BackupFailureReason
{
    None,
    RepositoryNotFound,
    RepositoryLocked,
    WrongPassword,
    ExecutionUnavailable,
    Unknown
}

public sealed record BackupOperationResult(
    BackupOperationState State,
    string? SnapshotId = null,
    IReadOnlyList<string>? Problems = null,
    BackupFailureReason FailureReason = BackupFailureReason.None)
{
    public IReadOnlyList<string> Problems { get; init; } = Problems ?? [];
}
