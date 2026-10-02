using Atlasum.Core.Analysis;
using Atlasum.Core.Persistence;

namespace Atlasum.Application.Dashboard;

/// <summary>
/// Produces bounded duplicate-candidate hints for a completed scan without reading file contents.
/// </summary>
public sealed class ScanDuplicateCandidatesService
{
    private const int DefaultGroupLimit = 10;
    private const int DefaultFileLimit = 10;

    private readonly IScanSessionRepository _scanSessionRepository;

    /// <summary>
    /// Creates the duplicate-candidate use case over the completed scan-session port.
    /// </summary>
    public ScanDuplicateCandidatesService(IScanSessionRepository scanSessionRepository)
    {
        _scanSessionRepository = scanSessionRepository ?? throw new ArgumentNullException(nameof(scanSessionRepository));
    }

    /// <summary>
    /// Returns bounded groups sharing a file size and extension; no content hash is computed.
    /// </summary>
    /// <exception cref="InvalidOperationException">Thrown when the requested completed scan does not exist.</exception>
    public ScanDuplicateCandidates GetCandidates(
        Guid scanId,
        int groupLimit = DefaultGroupLimit,
        int fileLimit = DefaultFileLimit)
    {
        if (groupLimit <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(groupLimit), "The number of candidate groups must be greater than zero.");
        }

        if (fileLimit <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(fileLimit), "The number of candidate files must be greater than zero.");
        }

        var session = _scanSessionRepository.Get(scanId)
            ?? throw new InvalidOperationException($"Completed scan was not found: {scanId:D}");
        var allGroups = new DuplicateCandidateAnalyzer().Analyze(session.Files);

        return new ScanDuplicateCandidates(
            session.Id,
            allGroups.Take(groupLimit).Select(group => new ScanDuplicateCandidateGroup(
                group.Extension,
                group.SizeBytes,
                group.ReclaimableBytesIfOneCopyIsKept,
                group.Files.Count,
                group.Files.Take(fileLimit).Select(file => file.RelativePath).ToArray(),
                group.Files.Count > fileLimit)).ToArray(),
            allGroups.Count > groupLimit);
    }
}

/// <summary>
/// Represents bounded groups of files that need SHA-256 verification before any cleanup decision.
/// </summary>
public sealed record ScanDuplicateCandidates(
    Guid ScanId,
    IReadOnlyList<ScanDuplicateCandidateGroup> Groups,
    bool HasMoreGroups);

/// <summary>
/// Represents one same-size and same-extension candidate group without asserting equal content.
/// </summary>
public sealed record ScanDuplicateCandidateGroup(
    string Extension,
    long SizeBytes,
    long ReclaimableBytesIfOneCopyIsKept,
    int FileCount,
    IReadOnlyList<string> RelativePaths,
    bool HasMoreFiles);