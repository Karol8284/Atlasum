namespace Atlasum.Application.Backup;

public interface IBackupEngine
{
    Task<BackupOperationResult> InitializeRepositoryAsync(
        string repositoryId,
        CancellationToken cancellationToken = default);

    Task<BackupOperationResult> CheckRepositoryAsync(
        string repositoryId,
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
