using Atlasum.Core.Inventory;

namespace Atlasum.Core.Reporting;

public sealed record ExtensionSummary(
    string Extension,
    long FileCount,
    long TotalSizeBytes);

public sealed record FileSizeSummary(
    string RelativePath,
    long SizeBytes);

public sealed record FolderSizeSummary(
    string RelativePath,
    long FileCount,
    long TotalSizeBytes);

public sealed record ScanReport(
    string RootPath,
    long FileCount,
    long TotalSizeBytes,
    IReadOnlyList<ExtensionSummary> Extensions,
    IReadOnlyList<FileSizeSummary> LargestFiles,
    IReadOnlyList<FolderSizeSummary> LargestFolders,
    IReadOnlyList<ScanError> Errors);