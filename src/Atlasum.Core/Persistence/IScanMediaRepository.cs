using Atlasum.Core.Inventory;

namespace Atlasum.Core.Persistence;

/// <summary>
/// Provides bounded media queries for one completed scan.
/// </summary>
public interface IScanMediaRepository
{
    /// <summary>
    /// Returns one bounded gallery page without loading the complete scan into memory.
    /// </summary>
    ScanMediaPage GetMediaPage(
        Guid scanId,
        int offset,
        int itemLimit);
}

/// <summary>
/// Contains one bounded page of browser-renderable media metadata.
/// </summary>
public sealed record ScanMediaPage(
    Guid ScanId,
    string RootPath,
    IReadOnlyList<FileRecord> Items,
    bool HasMoreItems);
