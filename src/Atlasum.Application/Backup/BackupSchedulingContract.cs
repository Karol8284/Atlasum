namespace Atlasum.Application.Backup;

public enum BackupTriggerKind
{
    Manual,
    Startup,
    Shutdown,
    ScheduleTick,
    NetworkConnected,
    DeviceConnected
}

public enum BackupJobState
{
    Idle,
    Running,
    Complete,
    Paused,
    Failed
}

public sealed record BackupTriggerPolicy(
    bool RunOnStartup = false,
    bool RunOnShutdown = false,
    bool RunOnNetworkConnection = false,
    bool RunOnDeviceConnection = false,
    TimeSpan? Interval = null,
    IReadOnlyList<TimeOnly>? DailyLocalTimes = null,
    IReadOnlyList<string>? AllowedNetworkNames = null,
    IReadOnlyList<string>? AllowedDeviceIds = null,
    bool AllowMeteredNetwork = false,
    TimeSpan? VerificationInterval = null)
{
    public IReadOnlyList<TimeOnly> DailyLocalTimes { get; init; } =
        DailyLocalTimes ?? [];
    public IReadOnlyList<string> AllowedNetworkNames { get; init; } =
        AllowedNetworkNames ?? [];
    public IReadOnlyList<string> AllowedDeviceIds { get; init; } =
        AllowedDeviceIds ?? [];
}

public sealed record BackupJobDefinition(
    Guid JobId,
    string RepositoryId,
    string SourcePath,
    BackupTriggerPolicy Triggers,
    IReadOnlyList<string>? ExclusionPatterns = null,
    string? DisplayName = null,
    Guid? ProtectionSetId = null,
    BackupDataClassification Classification = BackupDataClassification.Unclassified,
    BackupStorageMedium SourceMedium = BackupStorageMedium.Unknown,
    BackupStorageMedium RepositoryMedium = BackupStorageMedium.Unknown,
    bool IsRepositoryOffsite = false,
    string? RepositoryDisplayLocation = null)
{
    public IReadOnlyList<string> ExclusionPatterns { get; init; } =
        ExclusionPatterns ?? [];
}

public sealed record BackupTriggerContext(
    BackupTriggerKind Kind,
    bool IsNetworkConnected = true,
    bool IsMeteredNetwork = false,
    string? NetworkName = null,
    IReadOnlyList<string>? ConnectedDeviceIds = null,
    Guid? JobId = null)
{
    public IReadOnlyList<string> ConnectedDeviceIds { get; init; } =
        ConnectedDeviceIds ?? [];
}

public sealed record BackupJobStatus(
    Guid JobId,
    BackupJobState State,
    BackupTriggerKind? LastTrigger = null,
    DateTimeOffset? LastStartedAtUtc = null,
    DateTimeOffset? LastCompletedAtUtc = null,
    DateTimeOffset? PausedUntilUtc = null,
    string? PauseReason = null,
    string? LastError = null,
    string? LastSnapshotId = null,
    DateTimeOffset? LastVerificationAtUtc = null,
    bool? LastVerificationSucceeded = null,
    IReadOnlyList<string>? LastVerificationErrors = null)
{
    public IReadOnlyList<string> LastVerificationErrors { get; init; } =
        LastVerificationErrors ?? [];
}

public sealed record BackupCoordinatorResult(
    Guid JobId,
    bool Started,
    BackupJobState State,
    string? Reason = null,
    BackupOperationResult? OperationResult = null);

public sealed record BackupWorkerSnapshot(
    IReadOnlyList<BackupJobStatus> Jobs,
    IReadOnlyList<BackupProgress> ActiveProgress,
    IReadOnlyList<BackupWorkerJobPolicy>? Policies = null,
    IReadOnlyList<BackupJobStatusHistoryEntry>? StatusHistory = null)
{
    public IReadOnlyList<BackupWorkerJobPolicy> Policies { get; init; } =
        Policies ?? [];
    public IReadOnlyList<BackupJobStatusHistoryEntry> StatusHistory { get; init; } =
        StatusHistory ?? [];
}

public sealed record BackupJobStatusHistoryEntry(
    DateTimeOffset RecordedAtUtc,
    BackupJobStatus Status);

public sealed record BackupWorkerJobPolicy(
    Guid JobId,
    string DisplayName,
    string RepositoryId,
    BackupTriggerPolicy Triggers,
    Guid? ProtectionSetId = null,
    BackupDataClassification Classification = BackupDataClassification.Unclassified,
    BackupStorageMedium SourceMedium = BackupStorageMedium.Unknown,
    BackupStorageMedium RepositoryMedium = BackupStorageMedium.Unknown,
    bool IsRepositoryOffsite = false,
    string? RepositoryDisplayLocation = null);

public interface IBackupWorkerControl
{
    Task<BackupWorkerSnapshot> GetSnapshotAsync(
        CancellationToken cancellationToken = default);

    Task TriggerAsync(
        BackupTriggerContext trigger,
        CancellationToken cancellationToken = default);

    Task PauseAsync(
        Guid jobId,
        string reason,
        TimeSpan? duration = null,
        CancellationToken cancellationToken = default);

    Task ResumeAsync(
        Guid jobId,
        CancellationToken cancellationToken = default);

    Task<BackupVerificationResult> VerifyLatestAsync(
        Guid jobId,
        CancellationToken cancellationToken = default);

    Task UpdateTriggerPolicyAsync(
        Guid jobId,
        BackupTriggerPolicy policy,
        CancellationToken cancellationToken = default);
}
