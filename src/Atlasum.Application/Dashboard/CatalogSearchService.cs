using Atlasum.Core.Catalog;
using Atlasum.Core.Inventory;

namespace Atlasum.Application.Dashboard;

/// <summary>
/// Searches user-owned local catalog annotations without accessing physical file contents.
/// </summary>
public sealed class CatalogSearchService
{
    private readonly PersonalCatalogService _personalCatalogService;
    private readonly IArchiveDiskCatalog? _archiveDiskCatalog;

    /// <summary>
    /// Creates a bounded catalog-search use case.
    /// </summary>
    public CatalogSearchService(PersonalCatalogService personalCatalogService)
        : this(personalCatalogService, null)
    {
    }

    public CatalogSearchService(
        PersonalCatalogService personalCatalogService,
        IArchiveDiskCatalog? archiveDiskCatalog)
    {
        _personalCatalogService = personalCatalogService ?? throw new ArgumentNullException(nameof(personalCatalogService));
        _archiveDiskCatalog = archiveDiskCatalog;
    }

    /// <summary>
    /// Searches annotation paths, categories, tags, notes, relation types and relation targets.
    /// </summary>
    public IReadOnlyList<CatalogSearchResult> Search(string? text, int take = 50)
    {
        return Search(new CatalogSearchFilter(Text: text), take);
    }

    /// <summary>
    /// Searches catalog annotations using reusable metadata predicates.
    /// </summary>
    public IReadOnlyList<CatalogSearchResult> Search(CatalogSearchFilter filter, int take = 50)
    {
        ArgumentNullException.ThrowIfNull(filter);

        var normalizedFilter = filter.Normalize();
        if (normalizedFilter.IsEmpty)
        {
            return [];
        }

        var searchLimit = normalizedFilter.Availability == CatalogSearchAvailability.All
            ? take
            : 500;
        var entries = _personalCatalogService.Search(normalizedFilter, searchLimit);
        var results = new List<CatalogSearchResult>(entries.Count);

        foreach (var entry in entries)
        {
            var availability = ResolveAvailability(entry.ItemPath, out var diskLabel);
            if (normalizedFilter.Availability != CatalogSearchAvailability.All
                && normalizedFilter.Availability != availability)
            {
                continue;
            }

            results.Add(new CatalogSearchResult(
                entry.ItemPath,
                entry.CategoryPath,
                entry.Note,
                entry.Tags,
                entry.Relations
                    .Select(relation => new CatalogSearchRelation(relation.TargetPath, relation.RelationType))
                    .ToArray(),
                entry.UpdatedAtUtc,
                availability,
                diskLabel));

            if (results.Count >= take)
            {
                break;
            }
        }

        return results;
    }

    private CatalogSearchAvailability ResolveAvailability(
        string itemPath,
        out string? diskLabel)
    {
        diskLabel = null;
        if (_archiveDiskCatalog is not null)
        {
            foreach (var disk in _archiveDiskCatalog.List())
            {
                var status = _archiveDiskCatalog.GetStatus(disk);
                if (status.RootPath is null
                    || !IsUnderRoot(itemPath, status.RootPath))
                {
                    continue;
                }

                diskLabel = disk.Label;
                return status.Availability switch
                {
                    ArchiveDiskAvailability.Online => CatalogSearchAvailability.Online,
                    ArchiveDiskAvailability.Offline => CatalogSearchAvailability.Offline,
                    _ => CatalogSearchAvailability.All
                };
            }
        }

        var rootPath = Path.GetPathRoot(itemPath);
        if (string.IsNullOrWhiteSpace(rootPath))
        {
            return CatalogSearchAvailability.All;
        }

        return Directory.Exists(rootPath)
            ? CatalogSearchAvailability.Online
            : CatalogSearchAvailability.Offline;
    }

    private static bool IsUnderRoot(string itemPath, string rootPath)
    {
        var fullItemPath = Path.GetFullPath(itemPath);
        var fullRootPath = Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(rootPath));
        var relativePath = Path.GetRelativePath(fullRootPath, fullItemPath);

        return relativePath != ".."
            && !relativePath.StartsWith(
                ".." + Path.DirectorySeparatorChar,
                StringComparison.Ordinal);
    }
}

/// <summary>
/// Represents a catalog search result with all stored annotation metadata.
/// </summary>
public sealed record CatalogSearchResult(
    string ItemPath,
    string? CategoryPath,
    string? Note,
    IReadOnlyList<string> Tags,
    IReadOnlyList<CatalogSearchRelation> Relations,
    DateTime UpdatedAtUtc,
    CatalogSearchAvailability Availability = CatalogSearchAvailability.All,
    string? DiskLabel = null);

/// <summary>
/// Represents one directional relation attached to a catalog search result.
/// </summary>
public sealed record CatalogSearchRelation(string TargetPath, string RelationType);