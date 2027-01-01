using Atlasum.Core.Inventory;
using Atlasum.Core.Persistence;

namespace Atlasum.Application.Dashboard;

/// <summary>
/// Reads a bounded, read-only media projection from the latest completed local scan.
/// </summary>
public sealed class LocalMediaCatalogService
{
    private readonly IScanSessionRepository _scanSessionRepository;
    private readonly IScanFileQueryRepository _scanFileQueryRepository;

    public LocalMediaCatalogService(
        IScanSessionRepository scanSessionRepository,
        IScanFileQueryRepository scanFileQueryRepository)
    {
        _scanSessionRepository = scanSessionRepository
            ?? throw new ArgumentNullException(nameof(scanSessionRepository));
        _scanFileQueryRepository = scanFileQueryRepository
            ?? throw new ArgumentNullException(nameof(scanFileQueryRepository));
    }

    public LocalMediaCatalog GetLatest(
        MediaKind kind = MediaKind.All,
        int skip = 0,
        int take = 60)
    {
        if (skip < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(skip));
        }
        if (take is <= 0 or > 500)
        {
            throw new ArgumentOutOfRangeException(
                nameof(take),
                "Media page size must be between 1 and 500.");
        }

        var latest = _scanSessionRepository.ListRecent(1).FirstOrDefault();
        if (latest is null)
        {
            return new LocalMediaCatalog(null, [], 0);
        }

        var page = _scanFileQueryRepository.ListMediaFiles(
            latest.Id,
            kind,
            skip,
            take);
        return new LocalMediaCatalog(
            latest,
            page.Files,
            page.TotalCount);
    }
}

public sealed record LocalMediaCatalog(
    ScanSessionSummary? LatestScan,
    IReadOnlyList<FileRecord> Files,
    long TotalCount);
