namespace Atlasum.Core.Catalog;

/// <summary>
/// Owns validation and normalization rules for private catalog annotations.
/// </summary>
public sealed class PersonalCatalogService
{
    private readonly ICatalogRepository _repository;

    /// <summary>
    /// Creates the service over a persistent catalog repository.
    /// </summary>
    public PersonalCatalogService(ICatalogRepository repository)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
    }

    /// <summary>
    /// Assigns one hierarchical category to an item.
    /// </summary>
    public CatalogEntry SetCategory(string itemPath, string categoryPath)
    {
        var normalizedCategoryPath = NormalizeCategoryPath(categoryPath);
        return Update(itemPath, entry => entry with { CategoryPath = normalizedCategoryPath });
    }

    /// <summary>
    /// Clears a category without affecting tags, notes or relations on the same item.
    /// </summary>
    public CatalogEntry? ClearCategory(string itemPath)
    {
        return UpdateExisting(itemPath, entry => entry with { CategoryPath = null });
    }

    /// <summary>
    /// Adds a tag when it is not already assigned to the item.
    /// </summary>
    public CatalogEntry AddTag(string itemPath, string tag)
    {
        var normalizedTag = NormalizeRequiredText(tag, nameof(tag));

        return Update(itemPath, entry =>
        {
            var tags = entry.Tags
                .Append(normalizedTag)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(value => value, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            return entry with { Tags = tags };
        });
    }

    /// <summary>
    /// Removes one tag without affecting the remaining annotation data.
    /// </summary>
    public CatalogEntry? RemoveTag(string itemPath, string tag)
    {
        var normalizedTag = NormalizeRequiredText(tag, nameof(tag));

        return UpdateExisting(itemPath, entry => entry with
        {
            Tags = entry.Tags
                .Where(existingTag => !string.Equals(existingTag, normalizedTag, StringComparison.OrdinalIgnoreCase))
                .ToArray()
        });
    }

    /// <summary>
    /// Sets a private note; an empty note clears the existing value.
    /// </summary>
    public CatalogEntry SetNote(string itemPath, string? note)
    {
        var normalizedNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        return Update(itemPath, entry => entry with { Note = normalizedNote });
    }

    /// <summary>
    /// Adds a directional relation from one catalogue item to another.
    /// </summary>
    public CatalogEntry AddRelation(string sourcePath, string targetPath, string relationType)
    {
        var normalizedSourcePath = NormalizePath(sourcePath);
        var normalizedTargetPath = NormalizePath(targetPath);

        if (string.Equals(normalizedSourcePath, normalizedTargetPath, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("An item cannot be related to itself.", nameof(targetPath));
        }

        var normalizedRelationType = NormalizeRequiredText(relationType, nameof(relationType));

        return Update(normalizedSourcePath, entry =>
        {
            var relations = entry.Relations
                .Append(new CatalogRelation(normalizedTargetPath, normalizedRelationType))
                .DistinctBy(
                    relation => (relation.TargetPath, relation.RelationType),
                    CatalogRelationComparer.Instance)
                .OrderBy(relation => relation.RelationType, StringComparer.OrdinalIgnoreCase)
                .ThenBy(relation => relation.TargetPath, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            return entry with { Relations = relations };
        });
    }

    /// <summary>
    /// Removes one directed relation without affecting other metadata on the source item.
    /// </summary>
    public CatalogEntry? RemoveRelation(string sourcePath, string targetPath, string relationType)
    {
        var normalizedSourcePath = NormalizePath(sourcePath);
        var normalizedTargetPath = NormalizePath(targetPath);
        var normalizedRelationType = NormalizeRequiredText(relationType, nameof(relationType));

        return UpdateExisting(normalizedSourcePath, entry => entry with
        {
            Relations = entry.Relations
                .Where(relation => !CatalogRelationComparer.Instance.Equals(
                    (relation.TargetPath, relation.RelationType),
                    (normalizedTargetPath, normalizedRelationType)))
                .ToArray()
        });
    }

    /// <summary>
    /// Deletes every locally stored annotation owned by the path without touching the physical item.
    /// </summary>
    public bool Delete(string itemPath)
    {
        return _repository.Delete(NormalizePath(itemPath));
    }

    /// <summary>
    /// Returns the annotation for a physical path.
    /// </summary>
    public CatalogEntry? Get(string itemPath)
    {
        return _repository.Get(NormalizePath(itemPath));
    }

    /// <summary>
    /// Searches the user's locally stored annotations.
    /// </summary>
    public IReadOnlyList<CatalogEntry> Search(string text, int take = 50)
    {
        var normalizedText = NormalizeRequiredText(text, nameof(text));

        return Search(new CatalogSearchFilter(Text: normalizedText), take);
    }

    /// <summary>
    /// Searches the user's locally stored annotations with metadata predicates.
    /// </summary>
    public IReadOnlyList<CatalogEntry> Search(CatalogSearchFilter filter, int take = 50)
    {
        ArgumentNullException.ThrowIfNull(filter);

        if (take is <= 0 or > 500)
        {
            throw new ArgumentOutOfRangeException(nameof(take), "The search result limit must be between 1 and 500.");
        }

        var normalizedFilter = filter.Normalize();
        return normalizedFilter.IsEmpty
            ? []
            : _repository.Search(normalizedFilter, take);
    }

    private CatalogEntry Update(string itemPath, Func<CatalogEntry, CatalogEntry> update)
    {
        ArgumentNullException.ThrowIfNull(update);

        var normalizedPath = NormalizePath(itemPath);
        var current = _repository.Get(normalizedPath) ?? new CatalogEntry(
            normalizedPath,
            null,
            null,
            [],
            [],
            DateTime.UtcNow);
        var updated = update(current) with { ItemPath = normalizedPath, UpdatedAtUtc = DateTime.UtcNow };

        _repository.Save(updated);
        return updated;
    }

    private CatalogEntry? UpdateExisting(string itemPath, Func<CatalogEntry, CatalogEntry> update)
    {
        ArgumentNullException.ThrowIfNull(update);

        var normalizedPath = NormalizePath(itemPath);
        var current = _repository.Get(normalizedPath);
        if (current is null)
        {
            return null;
        }

        var updated = update(current) with { ItemPath = normalizedPath, UpdatedAtUtc = DateTime.UtcNow };
        if (IsEmpty(updated))
        {
            _repository.Delete(normalizedPath);
            return null;
        }

        _repository.Save(updated);
        return updated;
    }

    private static bool IsEmpty(CatalogEntry entry)
    {
        return entry.CategoryPath is null
            && entry.Note is null
            && entry.Tags.Count == 0
            && entry.Relations.Count == 0;
    }

    private static string NormalizePath(string itemPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(itemPath);
        return Path.GetFullPath(itemPath);
    }

    private static string NormalizeCategoryPath(string categoryPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(categoryPath);

        var segments = categoryPath
            .Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        if (segments.Length == 0)
        {
            throw new ArgumentException("A category must contain at least one segment.", nameof(categoryPath));
        }

        return string.Join('/', segments);
    }

    private static string NormalizeRequiredText(string value, string parameterName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, parameterName);
        return value.Trim();
    }

    private sealed class CatalogRelationComparer : IEqualityComparer<(string TargetPath, string RelationType)>
    {
        public static CatalogRelationComparer Instance { get; } = new();

        public bool Equals((string TargetPath, string RelationType) left, (string TargetPath, string RelationType) right)
        {
            return string.Equals(left.TargetPath, right.TargetPath, StringComparison.OrdinalIgnoreCase)
                && string.Equals(left.RelationType, right.RelationType, StringComparison.OrdinalIgnoreCase);
        }

        public int GetHashCode((string TargetPath, string RelationType) value)
        {
            return HashCode.Combine(
                StringComparer.OrdinalIgnoreCase.GetHashCode(value.TargetPath),
                StringComparer.OrdinalIgnoreCase.GetHashCode(value.RelationType));
        }
    }
}