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
    private readonly IMediaMetadataReader? _mediaMetadataReader;

    public LocalMediaCatalogService(
        IScanSessionRepository scanSessionRepository,
        IScanFileQueryRepository scanFileQueryRepository,
        IMediaMetadataReader? mediaMetadataReader = null)
    {
        _scanSessionRepository = scanSessionRepository
            ?? throw new ArgumentNullException(nameof(scanSessionRepository));
        _scanFileQueryRepository = scanFileQueryRepository
            ?? throw new ArgumentNullException(nameof(scanFileQueryRepository));
        _mediaMetadataReader = mediaMetadataReader;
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
        var items = page.Files
            .Select(file => new LocalMediaCatalogItem(
                file,
                ReadMetadata(latest, file)))
            .ToArray();

        return new LocalMediaCatalog(
            latest,
            items,
            page.TotalCount);
    }

    public IReadOnlyList<MediaMonthSummary> GetTimeline(
        MediaKind kind = MediaKind.All)
    {
        var latest = _scanSessionRepository.ListRecent(1).FirstOrDefault();
        if (latest is null)
        {
            return [];
        }

        return _scanFileQueryRepository.ListMediaTimeline(
            latest.Id,
            kind);
    }

    private MediaMetadata ReadMetadata(
        ScanSessionSummary latest,
        FileRecord file)
    {
        if (_mediaMetadataReader is null)
        {
            return new MediaMetadata(null, null, null);
        }

        var absolutePath = Path.GetFullPath(
            Path.Combine(latest.RootPath, file.RelativePath));
        return _mediaMetadataReader.Read(absolutePath);
    }
}

public sealed record LocalMediaCatalog(
    ScanSessionSummary? LatestScan,
    IReadOnlyList<LocalMediaCatalogItem> Items,
    long TotalCount);

public sealed record LocalMediaCatalogItem(
    FileRecord File,
    MediaMetadata Metadata);
