using Atlasum.Core.Catalog;

namespace Atlasum.Application.Dashboard;

/// <summary>
/// Searches user-owned local catalog annotations without accessing physical file contents.
/// </summary>
public sealed class CatalogSearchService
{
    private readonly PersonalCatalogService _personalCatalogService;

    /// <summary>
    /// Creates a bounded catalog-search use case.
    /// </summary>
    public CatalogSearchService(PersonalCatalogService personalCatalogService)
    {
        _personalCatalogService = personalCatalogService ?? throw new ArgumentNullException(nameof(personalCatalogService));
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

        return _personalCatalogService.Search(normalizedFilter, take)
            .Select(entry => new CatalogSearchResult(
                entry.ItemPath,
                entry.CategoryPath,
                entry.Note,
                entry.Tags,
                entry.Relations
                    .Select(relation => new CatalogSearchRelation(relation.TargetPath, relation.RelationType))
                    .ToArray(),
                entry.UpdatedAtUtc))
            .ToArray();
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
    DateTime UpdatedAtUtc);

/// <summary>
/// Represents one directional relation attached to a catalog search result.
/// </summary>
public sealed record CatalogSearchRelation(string TargetPath, string RelationType);