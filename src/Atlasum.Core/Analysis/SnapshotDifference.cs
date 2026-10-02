namespace Atlasum.Core.Analysis;

/// <summary>
/// Summarizes added, removed and changed paths between two completed scan snapshots.
/// </summary>
public sealed record SnapshotDifference(
    IReadOnlyList<string> AddedPaths,
    IReadOnlyList<string> RemovedPaths,
    IReadOnlyList<string> ChangedPaths);