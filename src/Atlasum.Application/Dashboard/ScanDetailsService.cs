using Atlasum.Core.Inventory;
using Atlasum.Core.Persistence;
using Atlasum.Core.Reporting;

namespace Atlasum.Application.Dashboard;

/// <summary>
/// Builds bounded report details for one completed scan without exposing persistence to a presentation host.
/// </summary>
public sealed class ScanDetailsService
{
    private const int DefaultItemLimit = 10;

    private readonly IScanSessionRepository _scanSessionRepository;

    /// <summary>
    /// Creates the completed-scan detail use case over the scan-session port.
    /// </summary>
    public ScanDetailsService(IScanSessionRepository scanSessionRepository)
    {
        _scanSessionRepository = scanSessionRepository ?? throw new ArgumentNullException(nameof(scanSessionRepository));
    }

    /// <summary>
    /// Returns bounded reporting projections for a completed persisted scan.
    /// </summary>
    /// <exception cref="InvalidOperationException">Thrown when the requested completed scan does not exist.</exception>
    public ScanDetails GetDetails(Guid scanId, int itemLimit = DefaultItemLimit)
    {
        if (itemLimit <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(itemLimit), "The number of report items must be greater than zero.");
        }

        var session = _scanSessionRepository.Get(scanId)
            ?? throw new InvalidOperationException($"Completed scan was not found: {scanId:D}");
        var reportBuilder = new ScanReportBuilder(session.RootPath);

        foreach (var file in session.Files)
        {
            reportBuilder.Add(new FileDiscovered(file));
        }

        foreach (var scanError in session.Errors)
        {
            reportBuilder.Add(new ScanFailed(scanError));
        }

        var report = reportBuilder.Build();
        return new ScanDetails(
            session.Id,
            session.RootPath,
            session.CompletedAtUtc,
            report.FileCount,
            report.TotalSizeBytes,
            report.Extensions.Take(itemLimit).ToArray(),
            report.LargestFiles.Take(itemLimit).ToArray(),
            report.Errors.Take(itemLimit).ToArray(),
            report.Errors.Count > itemLimit);
    }
}

/// <summary>
/// Represents bounded, read-only report data for one completed scan.
/// </summary>
public sealed record ScanDetails(
    Guid ScanId,
    string RootPath,
    DateTime CompletedAtUtc,
    long FileCount,
    long TotalSizeBytes,
    IReadOnlyList<ExtensionSummary> Extensions,
    IReadOnlyList<FileSizeSummary> LargestFiles,
    IReadOnlyList<ScanError> Errors,
    bool HasMoreErrors);