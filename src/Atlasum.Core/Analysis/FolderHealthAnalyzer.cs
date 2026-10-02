using Atlasum.Core.Inventory;

namespace Atlasum.Core.Analysis;

/// <summary>
/// Detects structural and naming conditions in a scanned hierarchy that may hinder organization.
/// </summary>
public sealed class FolderHealthAnalyzer
{
    /// <summary>
    /// Creates non-destructive findings for unusually large folders, deep paths and temporary files.
    /// </summary>
    public IReadOnlyList<FolderHealthFinding> Analyze(
        IEnumerable<FileRecord> files,
        int largeFolderFileThreshold = 1_000,
        int deepPathThreshold = 8)
    {
        ArgumentNullException.ThrowIfNull(files);

        if (largeFolderFileThreshold <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(largeFolderFileThreshold));
        }

        if (deepPathThreshold < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(deepPathThreshold));
        }

        var fileList = files.ToArray();
        var findings = new List<FolderHealthFinding>();

        foreach (var folder in fileList
                     .GroupBy(file => Path.GetDirectoryName(file.RelativePath) ?? ".", StringComparer.OrdinalIgnoreCase)
                     .Where(group => group.LongCount() >= largeFolderFileThreshold)
                     .OrderByDescending(group => group.LongCount()))
        {
            findings.Add(new FolderHealthFinding(
                "LargeFolder",
                folder.Key,
                $"The folder contains {folder.LongCount()} files; consider grouping it into smaller areas.",
                folder.LongCount()));
        }

        foreach (var file in fileList.Where(file => GetDirectoryDepth(file.RelativePath) > deepPathThreshold))
        {
            findings.Add(new FolderHealthFinding(
                "DeepPath",
                file.RelativePath,
                $"The path is nested {GetDirectoryDepth(file.RelativePath)} levels below the root.",
                1));
        }

        foreach (var file in fileList.Where(file => IsTemporaryFile(file.Name, file.Extension)))
        {
            findings.Add(new FolderHealthFinding(
                "TemporaryFile",
                file.RelativePath,
                "The file name or extension suggests temporary working data; review it before deletion.",
                1));
        }

        return findings
            .OrderBy(finding => finding.Kind, StringComparer.OrdinalIgnoreCase)
            .ThenBy(finding => finding.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static int GetDirectoryDepth(string relativePath)
    {
        var directoryPath = Path.GetDirectoryName(relativePath);
        return string.IsNullOrEmpty(directoryPath)
            ? 0
            : directoryPath.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries).Length;
    }

    private static bool IsTemporaryFile(string name, string extension)
    {
        return name.StartsWith("~$", StringComparison.Ordinal)
            || extension.Equals(".tmp", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".temp", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".bak", StringComparison.OrdinalIgnoreCase);
    }
}