namespace Atlasum.Core.Analysis;

/// <summary>
/// Contains confirmed duplicate groups, skipped paths and non-fatal read errors.
/// </summary>
public sealed record DuplicateVerificationResult(
    IReadOnlyList<VerifiedDuplicateGroup> Groups,
    IReadOnlyList<string> SkippedPaths,
    IReadOnlyList<string> Errors);