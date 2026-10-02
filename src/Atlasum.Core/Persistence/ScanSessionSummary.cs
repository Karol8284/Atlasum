namespace Atlasum.Core.Persistence;

/// <summary>
/// Contains lightweight information used to list stored scan sessions.
/// </summary>
public sealed record ScanSessionSummary(
    Guid Id,
    string RootPath,
    DateTime StartedAtUtc,
    DateTime CompletedAtUtc,
    long FileCount,
    long TotalSizeBytes,
    long ErrorCount);