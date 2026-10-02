namespace Atlasum.Core.Catalog;

/// <summary>
/// Stores private catalog annotations independently of inventory scan sessions.
/// </summary>
public interface ICatalogRepository
{
    /// <summary>
    /// Returns the annotation for one path, or <see langword="null"/> when it has not been catalogued.
    /// </summary>
    CatalogEntry? Get(string itemPath);

    /// <summary>
    /// Replaces the complete annotation for a path.
    /// </summary>
    void Save(CatalogEntry entry);

    /// <summary>
    /// Removes the annotation owned by a path and its dependent tags and relations.
    /// </summary>
    bool Delete(string itemPath);

    /// <summary>
    /// Searches paths, categories, notes, tags and relationship types.
    /// </summary>
    IReadOnlyList<CatalogEntry> Search(string text, int take);

    /// <summary>
    /// Searches catalog metadata using a reusable set of predicates.
    /// </summary>
    IReadOnlyList<CatalogEntry> Search(CatalogSearchFilter filter, int take);
}