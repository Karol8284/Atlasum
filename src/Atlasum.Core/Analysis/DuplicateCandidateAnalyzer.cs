using Atlasum.Core.Inventory;

namespace Atlasum.Core.Analysis;

/// <summary>
/// Finds inexpensive duplicate candidates without reading file contents.
/// </summary>
public sealed class DuplicateCandidateAnalyzer
{
    /// <summary>
    /// Groups files by size and extension. Matching groups require hash verification before deletion decisions.
    /// </summary>
    public IReadOnlyList<DuplicateCandidateGroup> Analyze(IEnumerable<FileRecord> files)
    {
        ArgumentNullException.ThrowIfNull(files);

        return files
            .Where(file => file.SizeBytes > 0)
            .GroupBy(file => (NormalizeExtension(file.Extension), file.SizeBytes))
            .Where(group => group.Count() > 1)
            .Select(group =>
            {
                var groupedFiles = group
                    .OrderBy(file => file.RelativePath, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                return new DuplicateCandidateGroup(
                    group.Key.Item1,
                    group.Key.SizeBytes,
                    checked(group.Key.SizeBytes * (groupedFiles.Length - 1L)),
                    groupedFiles);
            })
            .OrderByDescending(group => group.ReclaimableBytesIfOneCopyIsKept)
            .ThenByDescending(group => group.Files.Count)
            .ThenBy(group => group.Extension, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static string NormalizeExtension(string extension)
    {
        return string.IsNullOrWhiteSpace(extension) ? "[none]" : extension.ToLowerInvariant();
    }
}