namespace Atlasum.Application.Backup;

public sealed record BackupVerificationResult(
    bool IsProtected,
    string? SnapshotId,
    int VerifiedFileCount,
    long VerifiedByteCount,
    IReadOnlyList<string> Errors);
