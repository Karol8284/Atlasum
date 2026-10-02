namespace Atlasum.Core.Persistence;

/// <summary>
/// Describes scan facts persisted before a process stopped without completing the session.
/// </summary>
public sealed record IncompleteScanSessionSummary(
    Guid Id,
    string RootPath,
    DateTime StartedAtUtc,
    long FileCount,
    long TotalSizeBytes,
    long ErrorCount);