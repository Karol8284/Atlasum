namespace Atlasum.Core.Analysis;

/// <summary>
/// Summarizes scanned file activity for one calendar month.
/// </summary>
public sealed record TimelineEntry(DateOnly Month, long FileCount, long TotalSizeBytes);