namespace Atlasum.Core.Catalog;

/// <summary>
/// Persists named personal-catalog views independently of inventory sessions.
/// </summary>
public interface ICatalogViewRepository
{
    /// <summary>
    /// Lists saved views ordered by most recent update.
    /// </summary>
    IReadOnlyList<CatalogSavedView> List();

    /// <summary>
    /// Inserts or replaces a saved view.
    /// </summary>
    void Save(CatalogSavedView view);

    /// <summary>
    /// Removes one saved view.
    /// </summary>
    bool Delete(Guid id);
}