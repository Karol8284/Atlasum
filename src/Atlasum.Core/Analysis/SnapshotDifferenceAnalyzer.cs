using Atlasum.Core.Inventory;

namespace Atlasum.Core.Analysis;

/// <summary>
/// Compares two file snapshots by their relative paths and stable metadata.
/// </summary>
public sealed class SnapshotDifferenceAnalyzer
{
    /// <summary>
    /// Detects additions, removals and metadata changes without inferring a move as a certainty.
    /// </summary>
    public SnapshotDifference Compare(IEnumerable<FileRecord> olderFiles, IEnumerable<FileRecord> newerFiles)
    {
        ArgumentNullException.ThrowIfNull(olderFiles);
        ArgumentNullException.ThrowIfNull(newerFiles);

        var olderByPath = olderFiles.ToDictionary(file => file.RelativePath, StringComparer.OrdinalIgnoreCase);
        var newerByPath = newerFiles.ToDictionary(file => file.RelativePath, StringComparer.OrdinalIgnoreCase);

        var added = newerByPath.Keys
            .Except(olderByPath.Keys, StringComparer.OrdinalIgnoreCase)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var removed = olderByPath.Keys
            .Except(newerByPath.Keys, StringComparer.OrdinalIgnoreCase)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var changed = newerByPath
            .Where(pair => olderByPath.TryGetValue(pair.Key, out var olderFile) && HasChanged(olderFile, pair.Value))
            .Select(pair => pair.Key)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return new SnapshotDifference(added, removed, changed);
    }

    private static bool HasChanged(FileRecord olderFile, FileRecord newerFile)
    {
        return olderFile.SizeBytes != newerFile.SizeBytes
            || olderFile.LastWriteTimeUtc != newerFile.LastWriteTimeUtc
            || !string.Equals(olderFile.Extension, newerFile.Extension, StringComparison.OrdinalIgnoreCase);
    }
}