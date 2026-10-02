namespace Atlasum.Core.Archives;

/// <summary>
/// Represents the safe metadata-only outcome of inspecting an archive.
/// </summary>
public sealed record ArchiveInspectionResult(
    ArchiveInspectionStatus Status,
    long EntryCount,
    long TotalCompressedSizeBytes,
    long TotalUncompressedSizeBytes,
    IReadOnlyList<ArchiveEntrySummary> Entries,
    IReadOnlyList<string> Warnings);