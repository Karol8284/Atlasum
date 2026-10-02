using Atlasum.Core.Inventory;

namespace Atlasum.Core.Analysis;

/// <summary>
/// Builds a local activity timeline from file modification timestamps.
/// </summary>
public sealed class ContentTimelineAnalyzer
{
    /// <summary>
    /// Groups files by their UTC modification month. This is metadata, not a claim about event date.
    /// </summary>
    public IReadOnlyList<TimelineEntry> Analyze(IEnumerable<FileRecord> files)
    {
        ArgumentNullException.ThrowIfNull(files);

        return files
            .GroupBy(file => new DateOnly(file.LastWriteTimeUtc.Year, file.LastWriteTimeUtc.Month, 1))
            .Select(group => new TimelineEntry(
                group.Key,
                group.LongCount(),
                group.Sum(file => file.SizeBytes)))
            .OrderBy(entry => entry.Month)
            .ToArray();
    }
}