namespace Atlasum.Core.Archives;

/// <summary>
/// Contains metadata read from an archive directory entry without extracting it.
/// </summary>
public sealed record ArchiveEntrySummary(
    string Path,
    long CompressedSizeBytes,
    long UncompressedSizeBytes,
    bool IsDirectory,
    bool HasSuspiciousPath,
    bool IsNestedArchive);