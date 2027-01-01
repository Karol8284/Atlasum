using Atlasum.Core.Content;
using Atlasum.Core.Inventory;
using Atlasum.Core.Persistence;

namespace Atlasum.Application.Dashboard;

/// <summary>
/// Produces a bounded local file-signature report for a completed scan without modifying files.
/// </summary>
public sealed class ScanFileSignatureService
{
    private const int DefaultFileLimit = 1_000;
    private const int DefaultFindingLimit = 10;

    private readonly IScanSessionRepository _scanSessionRepository;
    private readonly IScanFileQueryRepository? _fileQueryRepository;

    /// <summary>
    /// Creates the file-signature report use case over the completed scan-session port.
    /// </summary>
    public ScanFileSignatureService(IScanSessionRepository scanSessionRepository)
    {
        _scanSessionRepository = scanSessionRepository ?? throw new ArgumentNullException(nameof(scanSessionRepository));
        _fileQueryRepository = scanSessionRepository as IScanFileQueryRepository;
    }

    /// <summary>
    /// Reads short signatures for a deterministic, bounded subset of the selected scan's files.
    /// </summary>
    /// <exception cref="InvalidOperationException">Thrown when the requested completed scan does not exist.</exception>
    public ScanFileSignatureReport GetReport(
        Guid scanId,
        int fileLimit = DefaultFileLimit,
        int findingLimit = DefaultFindingLimit)
    {
        if (fileLimit <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(fileLimit), "The number of files to inspect must be greater than zero.");
        }

        if (findingLimit <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(findingLimit), "The number of findings to show must be greater than zero.");
        }

        string rootPath;
        IReadOnlyList<FileRecord> selectedFiles;
        long totalFileCount;
        if (_fileQueryRepository is not null)
        {
            var summary = _fileQueryRepository.GetSummary(scanId)
                ?? throw new InvalidOperationException(
                    $"Completed scan was not found: {scanId:D}");
            rootPath = summary.RootPath;
            var page = _fileQueryRepository.ListFiles(
                scanId,
                skip: 0,
                take: fileLimit);
            selectedFiles = page.Files;
            totalFileCount = page.TotalCount;
        }
        else
        {
            var session = _scanSessionRepository.Get(scanId)
                ?? throw new InvalidOperationException(
                    $"Completed scan was not found: {scanId:D}");
            rootPath = session.RootPath;
            totalFileCount = session.Files.Count;
            selectedFiles = session.Files
                .OrderBy(file => file.RelativePath, StringComparer.OrdinalIgnoreCase)
                .Take(fileLimit)
                .ToArray();
        }

        var findings = new FileSignatureAnalyzer().Analyze(
            rootPath,
            selectedFiles);
        var mismatches = findings.Where(finding => finding.HasExtensionMismatch).ToArray();
        var errors = findings.Where(finding => finding.Error is not null).ToArray();

        return new ScanFileSignatureReport(
            scanId,
            selectedFiles.Count,
            totalFileCount > selectedFiles.Count,
            findings.Count(finding => finding.DetectedContentType is not null),
            mismatches.Take(findingLimit).Select(finding => new FileSignatureMismatch(
                finding.RelativePath,
                finding.DeclaredExtension,
                finding.DetectedContentType!,
                finding.SuggestedExtension!)).ToArray(),
            mismatches.Length > findingLimit,
            errors.Take(findingLimit).Select(finding => new FileSignatureReadError(
                finding.RelativePath,
                finding.Error!)).ToArray(),
            errors.Length > findingLimit);
    }
}

/// <summary>
/// Contains bounded file-signature results for an explicitly selected scan session.
/// </summary>
public sealed record ScanFileSignatureReport(
    Guid ScanId,
    int InspectedFileCount,
    bool HasMoreFiles,
    int KnownContentTypeCount,
    IReadOnlyList<FileSignatureMismatch> Mismatches,
    bool HasMoreMismatches,
    IReadOnlyList<FileSignatureReadError> Errors,
    bool HasMoreErrors);

/// <summary>
/// Describes a file whose detected signature suggests a different extension.
/// </summary>
public sealed record FileSignatureMismatch(
    string RelativePath,
    string DeclaredExtension,
    string DetectedContentType,
    string SuggestedExtension);

/// <summary>
/// Describes a non-fatal local read failure during signature inspection.
/// </summary>
public sealed record FileSignatureReadError(string RelativePath, string Message);