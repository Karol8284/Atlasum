namespace Atlasum.Core.Catalog;

/// <summary>
/// Represents a named, reusable personal-catalog filter.
/// </summary>
public sealed record CatalogSavedView(
    Guid Id,
    string Name,
    CatalogSearchFilter Filter,
    DateTime UpdatedAtUtc);