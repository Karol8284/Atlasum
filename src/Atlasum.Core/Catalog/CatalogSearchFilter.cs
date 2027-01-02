namespace Atlasum.Core.Catalog;

/// <summary>
/// Describes the metadata predicates used when querying the personal catalog.
/// </summary>
public sealed record CatalogSearchFilter(
    string? Text = null,
    string? CategoryPath = null,
    string? Tag = null,
    string? RelationType = null,
    CatalogSearchAvailability Availability = CatalogSearchAvailability.All)
{
    /// <summary>
    /// Gets whether the filter contains no effective predicate.
    /// </summary>
    public bool IsEmpty => string.IsNullOrWhiteSpace(Text)
        && string.IsNullOrWhiteSpace(CategoryPath)
        && string.IsNullOrWhiteSpace(Tag)
        && string.IsNullOrWhiteSpace(RelationType)
        && Availability == CatalogSearchAvailability.All;

    /// <summary>
    /// Trims optional values before they are persisted or sent to a repository.
    /// </summary>
    public CatalogSearchFilter Normalize()
    {
        return this with
        {
            Text = NormalizeOptional(Text),
            CategoryPath = NormalizeOptional(CategoryPath),
            Tag = NormalizeOptional(Tag),
            RelationType = NormalizeOptional(RelationType),
            Availability = Availability
        };
    }

    private static string? NormalizeOptional(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
}