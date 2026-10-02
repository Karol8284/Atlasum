using Atlasum.Core.Analysis;
using Atlasum.Core.Persistence;

namespace Atlasum.Application.Dashboard;

/// <summary>
/// Produces a bounded monthly timeline from completed scan metadata.
/// </summary>
public sealed class ScanContentTimelineService
{
    private readonly IScanSessionRepository _scanSessionRepository;

    /// <summary>
    /// Creates the timeline use case over completed scan sessions.
    /// </summary>
    public ScanContentTimelineService(IScanSessionRepository scanSessionRepository)
    {
        _scanSessionRepository = scanSessionRepository ?? throw new ArgumentNullException(nameof(scanSessionRepository));
    }

    /// <summary>
    /// Returns the newest bounded monthly modification-time summaries for a selected scan.
    /// </summary>
    public ScanContentTimeline GetTimeline(Guid scanId, int monthLimit = 24)
    {
        if (monthLimit <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(monthLimit));
        }

        var session = _scanSessionRepository.Get(scanId)
            ?? throw new InvalidOperationException($"Completed scan was not found: {scanId:D}");
        var timeline = new ContentTimelineAnalyzer().Analyze(session.Files);
        var selectedEntries = timeline.OrderByDescending(entry => entry.Month).Take(monthLimit).ToArray();

        return new ScanContentTimeline(
            session.Id,
            selectedEntries.Select(entry => new ScanTimelineEntry(entry.Month, entry.FileCount, entry.TotalSizeBytes)).ToArray(),
            timeline.Count > selectedEntries.Length);
    }
}

/// <summary>Contains monthly modification-time metadata for a selected scan.</summary>
public sealed record ScanContentTimeline(Guid ScanId, IReadOnlyList<ScanTimelineEntry> Entries, bool HasMoreEntries);

/// <summary>Summarizes files modified in one UTC calendar month.</summary>
public sealed record ScanTimelineEntry(DateOnly Month, long FileCount, long TotalSizeBytes);