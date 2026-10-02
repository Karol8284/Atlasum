using Atlasum.Core.Analysis;
using Atlasum.Core.Persistence;

namespace Atlasum.Application.Dashboard;

/// <summary>
/// Produces bounded, non-destructive folder-health findings for a completed scan.
/// </summary>
public sealed class ScanFolderHealthService
{
    private const int DefaultFindingLimit = 20;

    private readonly IScanSessionRepository _scanSessionRepository;

    /// <summary>
    /// Creates the folder-health report use case over completed scan sessions.
    /// </summary>
    public ScanFolderHealthService(IScanSessionRepository scanSessionRepository)
    {
        _scanSessionRepository = scanSessionRepository ?? throw new ArgumentNullException(nameof(scanSessionRepository));
    }

    /// <summary>
    /// Returns a bounded projection of structural conditions that should be reviewed manually.
    /// </summary>
    public ScanFolderHealthReport GetReport(Guid scanId, int findingLimit = DefaultFindingLimit)
    {
        if (findingLimit <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(findingLimit), "The number of findings must be greater than zero.");
        }

        var session = _scanSessionRepository.Get(scanId)
            ?? throw new InvalidOperationException($"Completed scan was not found: {scanId:D}");
        var findings = new FolderHealthAnalyzer().Analyze(session.Files);

        return new ScanFolderHealthReport(
            session.Id,
            findings.Take(findingLimit).Select(finding => new ScanFolderHealthFinding(
                finding.Kind,
                finding.RelativePath,
                finding.Message,
                finding.FileCount)).ToArray(),
            findings.Count > findingLimit);
    }
}

/// <summary>
/// Contains bounded, review-only health findings for a selected scan session.
/// </summary>
public sealed record ScanFolderHealthReport(
    Guid ScanId,
    IReadOnlyList<ScanFolderHealthFinding> Findings,
    bool HasMoreFindings);

/// <summary>
/// Describes one condition in the scanned hierarchy without recommending an automatic operation.
/// </summary>
public sealed record ScanFolderHealthFinding(string Kind, string RelativePath, string Message, long FileCount);