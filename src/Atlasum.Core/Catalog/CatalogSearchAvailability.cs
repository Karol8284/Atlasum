namespace Atlasum.Core.Catalog;

/// <summary>
/// Filters catalog items by the current availability of their physical archive disk.
/// </summary>
public enum CatalogSearchAvailability
{
    All,
    Online,
    Offline
}
