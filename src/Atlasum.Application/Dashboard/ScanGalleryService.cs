using Atlasum.Core.Persistence;

namespace Atlasum.Application.Dashboard;

/// <summary>
/// Produces a bounded list of browser-renderable images from one completed scan.
/// </summary>
public sealed class ScanGalleryService
{
    private readonly IScanSessionRepository _scanSessionRepository;

    public ScanGalleryService(IScanSessionRepository scanSessionRepository)
    {
        _scanSessionRepository = scanSessionRepository ?? throw new ArgumentNullException(nameof(scanSessionRepository));
    }

    public ScanGallery GetGallery(Guid scanId, int itemLimit = 100)
    {
        return GetGallery(scanId, offset: 0, itemLimit);
    }

    public ScanGallery GetGallery(Guid scanId, int offset, int itemLimit)
    {
        if (offset < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(offset));
        }
        if (itemLimit <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(itemLimit));
        }

        if (_scanSessionRepository is IScanMediaRepository mediaRepository)
        {
            var page = mediaRepository.GetMediaPage(scanId, offset, itemLimit);
            var items = page.Items
                .Select(file => new ScanGalleryItem(
                    file.RelativePath,
                    file.Name,
                    file.Extension,
                    file.SizeBytes,
                    file.LastWriteTimeUtc,
                    file.CreatedTimeUtc))
                .ToArray();
            return new ScanGallery(scanId, page.RootPath, items, page.HasMoreItems);
        }

        var session = _scanSessionRepository.Get(scanId)
            ?? throw new InvalidOperationException($"Completed scan was not found: {scanId:D}");

        var fallbackItems = session.Files
            .Where(file => IsBrowserImage(file.Extension))
            .OrderByDescending(file => file.LastWriteTimeUtc)
            .ThenBy(file => file.RelativePath, StringComparer.OrdinalIgnoreCase)
            .Skip(offset)
            .Take(itemLimit)
            .Select(file => new ScanGalleryItem(
                file.RelativePath,
                file.Name,
                file.Extension,
                file.SizeBytes,
                file.LastWriteTimeUtc,
                file.CreatedTimeUtc))
            .ToArray();

        var imageCount = session.Files.Count(file => IsBrowserImage(file.Extension));
        return new ScanGallery(scanId, session.RootPath, fallbackItems, imageCount > fallbackItems.Length);
    }

    private static bool IsBrowserImage(string extension)
    {
        return extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".png", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".gif", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".webp", StringComparison.OrdinalIgnoreCase);
    }
}

public sealed record ScanGallery(
    Guid ScanId,
    string RootPath,
    IReadOnlyList<ScanGalleryItem> Items,
    bool HasMoreItems);

public sealed record ScanGalleryItem(
    string RelativePath,
    string Name,
    string Extension,
    long SizeBytes,
    DateTime LastWriteTimeUtc,
    DateTime CreatedTimeUtc);
