namespace Atlasum.Core.Backup;

/// <summary>
/// Reports whether an existing backup contains verifiable counterparts for source files.
/// </summary>
public sealed record BackupVerificationResult(
    long SourceFileCount,
    long VerifiedFileCount,
    IReadOnlyList<string> MissingPaths,
    IReadOnlyList<string> MismatchedPaths,
    IReadOnlyList<string> Errors)
{
    /// <summary>
    /// Gets whether every inspected source file has a matching backup counterpart.
    /// </summary>
    public bool IsHealthy => MissingPaths.Count == 0 && MismatchedPaths.Count == 0 && Errors.Count == 0;
}