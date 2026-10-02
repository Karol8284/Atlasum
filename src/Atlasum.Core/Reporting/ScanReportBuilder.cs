using Atlasum.Core.Inventory;

namespace Atlasum.Core.Reporting;

public sealed class ScanReportBuilder
{
    private const int TopItemsLimit = 10;

    private readonly string _rootPath;
    private readonly Dictionary<string, ExtensionAccumulator> _extensions = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, FolderAccumulator> _folders = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<FileSizeSummary> _largestFiles = [];
    private readonly List<ScanError> _errors = [];
    private long _fileCount;
    private long _totalSizeBytes;

    public ScanReportBuilder(string rootPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);
        _rootPath = rootPath;
    }

    public void Add(ScanEvent scanEvent)
    {
        ArgumentNullException.ThrowIfNull(scanEvent);

        switch (scanEvent)
        {
            case FileDiscovered fileDiscovered:
                AddFile(fileDiscovered.File);
                break;
            case ScanFailed scanFailed:
                _errors.Add(scanFailed.Error);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(scanEvent), scanEvent, "Unknown scan event.");
        }
    }

    public ScanReport Build()
    {
        return new ScanReport(
            _rootPath,
            _fileCount,
            _totalSizeBytes,
            _extensions
                .Select(pair => new ExtensionSummary(pair.Key, pair.Value.FileCount, pair.Value.TotalSizeBytes))
                .OrderByDescending(summary => summary.TotalSizeBytes)
                .ThenBy(summary => summary.Extension, StringComparer.OrdinalIgnoreCase)
                .ToArray(),
            _largestFiles.ToArray(),
            _folders
                .Select(pair => new FolderSizeSummary(pair.Key, pair.Value.FileCount, pair.Value.TotalSizeBytes))
                .OrderByDescending(summary => summary.TotalSizeBytes)
                .ThenBy(summary => summary.RelativePath, StringComparer.OrdinalIgnoreCase)
                .Take(TopItemsLimit)
                .ToArray(),
            _errors.ToArray());
    }

    private void AddFile(FileRecord file)
    {
        _fileCount++;
        _totalSizeBytes += file.SizeBytes;

        var extension = string.IsNullOrWhiteSpace(file.Extension)
            ? "[none]"
            : file.Extension.ToLowerInvariant();

        if (!_extensions.TryGetValue(extension, out var extensionAccumulator))
        {
            extensionAccumulator = new ExtensionAccumulator();
            _extensions.Add(extension, extensionAccumulator);
        }

        extensionAccumulator.FileCount++;
        extensionAccumulator.TotalSizeBytes += file.SizeBytes;

        _largestFiles.Add(new FileSizeSummary(file.RelativePath, file.SizeBytes));
        _largestFiles.Sort(CompareFileSizes);

        if (_largestFiles.Count > TopItemsLimit)
        {
            _largestFiles.RemoveAt(_largestFiles.Count - 1);
        }

        AddFolderStatistics(file);
    }

    private void AddFolderStatistics(FileRecord file)
    {
        var currentDirectory = Path.GetDirectoryName(file.RelativePath);

        while (true)
        {
            var relativeDirectory = string.IsNullOrEmpty(currentDirectory) ? "." : currentDirectory;

            if (!_folders.TryGetValue(relativeDirectory, out var folderAccumulator))
            {
                folderAccumulator = new FolderAccumulator();
                _folders.Add(relativeDirectory, folderAccumulator);
            }

            folderAccumulator.FileCount++;
            folderAccumulator.TotalSizeBytes += file.SizeBytes;

            if (relativeDirectory == ".")
            {
                break;
            }

            currentDirectory = Path.GetDirectoryName(relativeDirectory);
        }
    }

    private static int CompareFileSizes(FileSizeSummary left, FileSizeSummary right)
    {
        var sizeComparison = right.SizeBytes.CompareTo(left.SizeBytes);
        return sizeComparison != 0
            ? sizeComparison
            : string.Compare(left.RelativePath, right.RelativePath, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class ExtensionAccumulator
    {
        public long FileCount { get; set; }

        public long TotalSizeBytes { get; set; }
    }

    private sealed class FolderAccumulator
    {
        public long FileCount { get; set; }

        public long TotalSizeBytes { get; set; }
    }
}