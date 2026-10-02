using Atlasum.Core.Inventory;

namespace Atlasum.Core.Analysis;

/// <summary>
/// Groups files that require hash verification before they can be treated as duplicates.
/// </summary>
public sealed record DuplicateCandidateGroup(
    string Extension,
    long SizeBytes,
    long ReclaimableBytesIfOneCopyIsKept,
    IReadOnlyList<FileRecord> Files);