namespace Atlasum.Core.Catalog;

/// <summary>
/// Holds user-owned meaning assigned to a file or folder without changing its physical location.
/// </summary>
public sealed record CatalogEntry(
    string ItemPath,
    string? CategoryPath,
    string? Note,
    IReadOnlyList<string> Tags,
    IReadOnlyList<CatalogRelation> Relations,
    DateTime UpdatedAtUtc);