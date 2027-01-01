using Atlasum.Core.Catalog;
using Atlasum.Core.Inventory;
using Atlasum.Core.Persistence;

namespace Atlasum.Application.Dashboard;

/// <summary>
/// Edits private catalog annotations only for paths recorded in a selected completed scan.
/// </summary>
public sealed class ScanCatalogAnnotationService
{
    private readonly IScanSessionRepository _scanSessionRepository;
    private readonly IScanFileQueryRepository? _fileQueryRepository;
    private readonly PersonalCatalogService _personalCatalogService;

    /// <summary>
    /// Creates the catalog-annotation use case over completed scan facts and the private catalog.
    /// </summary>
    public ScanCatalogAnnotationService(
        IScanSessionRepository scanSessionRepository,
        PersonalCatalogService personalCatalogService)
    {
        _scanSessionRepository = scanSessionRepository ?? throw new ArgumentNullException(nameof(scanSessionRepository));
        _fileQueryRepository = scanSessionRepository as IScanFileQueryRepository;
        _personalCatalogService = personalCatalogService ?? throw new ArgumentNullException(nameof(personalCatalogService));
    }

    /// <summary>
    /// Returns the annotation currently assigned to a file from the selected scan.
    /// </summary>
    public ScanCatalogAnnotation GetAnnotation(Guid scanId, string relativePath)
    {
        return ToAnnotation(_personalCatalogService.Get(ResolveItemPath(scanId, relativePath)), GetRootPath(scanId));
    }

    /// <summary>
    /// Sets one hierarchical category for a file from the selected scan.
    /// </summary>
    public ScanCatalogAnnotation SetCategory(Guid scanId, string relativePath, string categoryPath)
    {
        return ToAnnotation(_personalCatalogService.SetCategory(ResolveItemPath(scanId, relativePath), categoryPath), GetRootPath(scanId));
    }

    /// <summary>
    /// Clears the category without changing tags or the note.
    /// </summary>
    public ScanCatalogAnnotation ClearCategory(Guid scanId, string relativePath)
    {
        return ToAnnotation(_personalCatalogService.ClearCategory(ResolveItemPath(scanId, relativePath)), GetRootPath(scanId));
    }

    /// <summary>
    /// Sets or clears the private note for a file from the selected scan.
    /// </summary>
    public ScanCatalogAnnotation SetNote(Guid scanId, string relativePath, string? note)
    {
        return ToAnnotation(_personalCatalogService.SetNote(ResolveItemPath(scanId, relativePath), note), GetRootPath(scanId));
    }

    /// <summary>
    /// Adds one normalized tag to a file from the selected scan.
    /// </summary>
    public ScanCatalogAnnotation AddTag(Guid scanId, string relativePath, string tag)
    {
        return ToAnnotation(_personalCatalogService.AddTag(ResolveItemPath(scanId, relativePath), tag), GetRootPath(scanId));
    }

    /// <summary>
    /// Removes one tag without changing other annotations.
    /// </summary>
    public ScanCatalogAnnotation RemoveTag(Guid scanId, string relativePath, string tag)
    {
        return ToAnnotation(_personalCatalogService.RemoveTag(ResolveItemPath(scanId, relativePath), tag), GetRootPath(scanId));
    }

    /// <summary>
    /// Adds a directional relation between two different files from the selected completed scan.
    /// </summary>
    public ScanCatalogAnnotation AddRelation(
        Guid scanId,
        string sourceRelativePath,
        string targetRelativePath,
        string relationType)
    {
        return ToAnnotation(
            _personalCatalogService.AddRelation(
                ResolveItemPath(scanId, sourceRelativePath),
                ResolveItemPath(scanId, targetRelativePath),
                relationType),
            GetRootPath(scanId));
    }

    /// <summary>
    /// Removes a directional relation between two files from the selected completed scan.
    /// </summary>
    public ScanCatalogAnnotation RemoveRelation(
        Guid scanId,
        string sourceRelativePath,
        string targetRelativePath,
        string relationType)
    {
        return ToAnnotation(
            _personalCatalogService.RemoveRelation(
                ResolveItemPath(scanId, sourceRelativePath),
                ResolveItemPath(scanId, targetRelativePath),
                relationType),
            GetRootPath(scanId));
    }

    private string ResolveItemPath(Guid scanId, string relativePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);

        string rootPath;
        FileRecord? scannedFile;
        if (_fileQueryRepository is not null)
        {
            var summary = _fileQueryRepository.GetSummary(scanId)
                ?? throw new InvalidOperationException(
                    $"Completed scan was not found: {scanId:D}");
            rootPath = Path.GetFullPath(summary.RootPath);
            scannedFile = _fileQueryRepository.GetFile(
                scanId,
                relativePath);
        }
        else
        {
            var session = _scanSessionRepository.Get(scanId)
                ?? throw new InvalidOperationException(
                    $"Completed scan was not found: {scanId:D}");
            rootPath = Path.GetFullPath(session.RootPath);
            scannedFile = session.Files.FirstOrDefault(file =>
                string.Equals(
                    file.RelativePath,
                    relativePath,
                    StringComparison.OrdinalIgnoreCase));
        }

        if (scannedFile is null)
        {
            throw new InvalidOperationException("The requested path is not part of the selected completed scan.");
        }

        var itemPath = Path.GetFullPath(Path.Combine(rootPath, scannedFile.RelativePath));
        var pathFromRoot = Path.GetRelativePath(rootPath, itemPath);

        if (Path.IsPathRooted(pathFromRoot)
            || string.Equals(pathFromRoot, "..", StringComparison.Ordinal)
            || pathFromRoot.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
            || pathFromRoot.StartsWith($"..{Path.AltDirectorySeparatorChar}", StringComparison.Ordinal))
        {
            throw new IOException("The stored relative path escapes the scanned root directory.");
        }

        return itemPath;
    }

    private string GetRootPath(Guid scanId)
    {
        if (_fileQueryRepository is not null)
        {
            var summary = _fileQueryRepository.GetSummary(scanId)
                ?? throw new InvalidOperationException(
                    $"Completed scan was not found: {scanId:D}");
            return Path.GetFullPath(summary.RootPath);
        }

        var session = _scanSessionRepository.Get(scanId)
            ?? throw new InvalidOperationException($"Completed scan was not found: {scanId:D}");
        return Path.GetFullPath(session.RootPath);
    }

    private static ScanCatalogAnnotation ToAnnotation(CatalogEntry? entry, string rootPath)
    {
        return entry is null
            ? new ScanCatalogAnnotation(null, null, [], [])
            : new ScanCatalogAnnotation(
                entry.CategoryPath,
                entry.Note,
                entry.Tags,
                entry.Relations
                    .Select(relation => TryGetRelativePath(rootPath, relation.TargetPath, out var targetRelativePath)
                        ? new ScanCatalogRelation(targetRelativePath, relation.RelationType)
                        : null)
                    .OfType<ScanCatalogRelation>()
                    .ToArray());
    }

    private static bool TryGetRelativePath(string rootPath, string path, out string relativePath)
    {
        relativePath = Path.GetRelativePath(rootPath, path);
        var isInsideRoot = !Path.IsPathRooted(relativePath)
            && !string.Equals(relativePath, "..", StringComparison.Ordinal)
            && !relativePath.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
            && !relativePath.StartsWith($"..{Path.AltDirectorySeparatorChar}", StringComparison.Ordinal);

        if (isInsideRoot)
        {
            relativePath = relativePath.Replace('\\', '/');
        }

        return isInsideRoot;
    }
}

/// <summary>
/// Contains user-owned catalog metadata without exposing the physical catalog key to the UI.
/// </summary>
public sealed record ScanCatalogAnnotation(
    string? CategoryPath,
    string? Note,
    IReadOnlyList<string> Tags,
    IReadOnlyList<ScanCatalogRelation> Relations);

/// <summary>
/// Describes a directed relation to another file from the selected completed scan.
/// </summary>
public sealed record ScanCatalogRelation(string TargetRelativePath, string RelationType);