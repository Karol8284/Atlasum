using Atlasum.Core.Inventory;

namespace Atlasum.Core.Analysis;

/// <summary>
/// Groups files with equal SHA-256 content hashes after explicit verification.
/// </summary>
public sealed record VerifiedDuplicateGroup(
    string Sha256,
    long SizeBytes,
    long ReclaimableBytesIfOneCopyIsKept,
    IReadOnlyList<FileRecord> Files);