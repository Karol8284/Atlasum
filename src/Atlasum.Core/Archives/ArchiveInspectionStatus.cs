namespace Atlasum.Core.Archives;

/// <summary>
/// Describes whether archive metadata could be inspected within configured safety limits.
/// </summary>
public enum ArchiveInspectionStatus
{
    Completed,
    EntryLimitExceeded,
    UncompressedSizeLimitExceeded
}