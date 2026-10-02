namespace Atlasum.Core.Catalog;

/// <summary>
/// Describes a user-declared relation between two catalogued paths.
/// </summary>
public sealed record CatalogRelation(string TargetPath, string RelationType);