using Atlasum.Core.Analysis;
using Atlasum.Core.Persistence;

namespace Atlasum.Application.Dashboard;

/// <summary>
/// Performs an explicitly requested, bounded SHA-256 verification of duplicate candidates.
/// </summary>
public sealed class ScanDuplicateVerificationService
{
    private const int DefaultCandidateGroupLimit = 20;
    private const int DefaultFileLimit = 10;

    private readonly IScanSessionRepository _scanSessionRepository;

    /// <summary>
    /// Creates the duplicate-verification use case over completed scan sessions.
    /// </summary>
    public ScanDuplicateVerificationService(IScanSessionRepository scanSessionRepository)
    {
        _scanSessionRepository = scanSessionRepository ?? throw new ArgumentNullException(nameof(scanSessionRepository));
    }

    /// <summary>
    /// Hashes the files from the highest-ranked candidate groups, keeping the Core 512 MB per-file limit.
    /// </summary>
    /// <exception cref="InvalidOperationException">Thrown when the requested completed scan does not exist.</exception>
    public ScanDuplicateVerificationReport Verify(
        Guid scanId,
        int candidateGroupLimit = DefaultCandidateGroupLimit,
        int fileLimit = DefaultFileLimit)
    {
        if (candidateGroupLimit <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(candidateGroupLimit), "The number of candidate groups must be greater than zero.");
        }

        if (fileLimit <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(fileLimit), "The number of files per verified group must be greater than zero.");
        }

        var session = _scanSessionRepository.Get(scanId)
            ?? throw new InvalidOperationException($"Completed scan was not found: {scanId:D}");
        var allCandidates = new DuplicateCandidateAnalyzer().Analyze(session.Files);
        var selectedCandidates = allCandidates.Take(candidateGroupLimit).ToArray();
        var result = new DuplicateHashVerifier().Verify(
            session.RootPath,
            selectedCandidates.SelectMany(group => group.Files));

        return new ScanDuplicateVerificationReport(
            session.Id,
            selectedCandidates.Length,
            allCandidates.Count > selectedCandidates.Length,
            result.Groups.Select(group => new ScanVerifiedDuplicateGroup(
                group.SizeBytes,
                group.ReclaimableBytesIfOneCopyIsKept,
                group.Files.Count,
                group.Files.Take(fileLimit).Select(file => file.RelativePath).ToArray(),
                group.Files.Count > fileLimit)).ToArray(),
            result.SkippedPaths.Count,
            result.Errors.Take(fileLimit).ToArray(),
            result.Errors.Count > fileLimit);
    }
}

/// <summary>
/// Contains bounded, hash-confirmed duplicate groups and non-fatal verification outcomes.
/// </summary>
public sealed record ScanDuplicateVerificationReport(
    Guid ScanId,
    int VerifiedCandidateGroupCount,
    bool HasMoreCandidateGroups,
    IReadOnlyList<ScanVerifiedDuplicateGroup> Groups,
    int SkippedFileCount,
    IReadOnlyList<string> Errors,
    bool HasMoreErrors);

/// <summary>
/// Represents files with equal SHA-256 content hashes, without authorizing any file operation.
/// </summary>
public sealed record ScanVerifiedDuplicateGroup(
    long SizeBytes,
    long ReclaimableBytesIfOneCopyIsKept,
    int FileCount,
    IReadOnlyList<string> RelativePaths,
    bool HasMoreFiles);