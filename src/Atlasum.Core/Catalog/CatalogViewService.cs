namespace Atlasum.Core.Catalog;

/// <summary>
/// Owns validation and lifecycle rules for saved catalog views.
/// </summary>
public sealed class CatalogViewService
{
    private const int MaximumNameLength = 120;

    private readonly ICatalogViewRepository _repository;

    /// <summary>
    /// Creates the saved-view service over a persistent repository.
    /// </summary>
    public CatalogViewService(ICatalogViewRepository repository)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
    }

    /// <summary>
    /// Returns all saved views in display order.
    /// </summary>
    public IReadOnlyList<CatalogSavedView> List()
    {
        return _repository.List();
    }

    /// <summary>
    /// Creates a named view for a non-empty catalog filter.
    /// </summary>
    public CatalogSavedView Save(string name, CatalogSearchFilter filter)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(filter);

        var normalizedName = name.Trim();
        if (normalizedName.Length > MaximumNameLength)
        {
            throw new ArgumentException($"A saved view name cannot exceed {MaximumNameLength} characters.", nameof(name));
        }

        var normalizedFilter = filter.Normalize();
        if (normalizedFilter.IsEmpty)
        {
            throw new ArgumentException("A saved view must contain at least one filter.", nameof(filter));
        }

        if (_repository.List().Any(view => string.Equals(view.Name, normalizedName, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException("A saved view with this name already exists.");
        }

        var view = new CatalogSavedView(Guid.NewGuid(), normalizedName, normalizedFilter, DateTime.UtcNow);
        _repository.Save(view);
        return view;
    }

    /// <summary>
    /// Deletes a saved view without changing catalog annotations or inventory data.
    /// </summary>
    public bool Delete(Guid id)
    {
        return _repository.Delete(id);
    }
}