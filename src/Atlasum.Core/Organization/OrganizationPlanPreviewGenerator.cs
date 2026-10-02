using Atlasum.Core.Inventory;

namespace Atlasum.Core.Organization;

/// <summary>
/// Converts organization recommendations into safe, non-executable relative-path move proposals.
/// </summary>
public sealed class OrganizationPlanPreviewGenerator
{
    /// <summary>
    /// Builds a preview and excludes ambiguous, invalid or no-op recommendations.
    /// </summary>
    public OrganizationPlanPreview Generate(
        IEnumerable<FileRecord> files,
        IEnumerable<OrganizationRecommendation> recommendations)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(recommendations);

        var filesByPath = files.ToDictionary(file => NormalizeRelativePath(file.RelativePath), StringComparer.OrdinalIgnoreCase);
        var candidates = new List<Candidate>();
        var skippedItems = new List<OrganizationPlanPreviewSkip>();

        foreach (var recommendation in recommendations)
        {
            if (!TryNormalizeRelativePath(recommendation.RelativePath, out var sourceRelativePath))
            {
                skippedItems.Add(new OrganizationPlanPreviewSkip(
                    recommendation.RelativePath,
                    "The recommendation source path is not a safe workspace-relative path."));
                continue;
            }

            if (!filesByPath.TryGetValue(sourceRelativePath, out var file))
            {
                skippedItems.Add(new OrganizationPlanPreviewSkip(
                    recommendation.RelativePath,
                    "The recommended file is not present in the selected scan session."));
                continue;
            }

            if (!TryNormalizeCategoryPath(recommendation.SuggestedCategoryPath, out var categorySegments))
            {
                skippedItems.Add(new OrganizationPlanPreviewSkip(
                    recommendation.RelativePath,
                    "The suggested category is not a safe relative destination path."));
                continue;
            }

            var destinationRelativePath = Path.Combine([.. categorySegments, file.Name]);
            if (string.Equals(sourceRelativePath, destinationRelativePath, StringComparison.OrdinalIgnoreCase))
            {
                skippedItems.Add(new OrganizationPlanPreviewSkip(
                    recommendation.RelativePath,
                    "The file is already located at the suggested destination path."));
                continue;
            }

            candidates.Add(new Candidate(
                sourceRelativePath,
                destinationRelativePath,
                recommendation.Confidence,
                recommendation.Reason));
        }

        var duplicateSources = candidates
            .GroupBy(candidate => candidate.SourceRelativePath, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .SelectMany(group => group)
            .ToHashSet();
        var conflictingDestinations = candidates
            .GroupBy(candidate => candidate.DestinationRelativePath, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .SelectMany(group => group)
            .ToHashSet();

        foreach (var candidate in candidates.Where(candidate => duplicateSources.Contains(candidate)))
        {
            skippedItems.Add(new OrganizationPlanPreviewSkip(
                candidate.SourceRelativePath,
                "Multiple recommendations were generated for the same source file."));
        }

        foreach (var candidate in candidates.Where(candidate => conflictingDestinations.Contains(candidate)))
        {
            skippedItems.Add(new OrganizationPlanPreviewSkip(
                candidate.SourceRelativePath,
                $"Another recommendation also targets '{candidate.DestinationRelativePath}'."));
        }

        var previewItems = candidates
            .Where(candidate => !duplicateSources.Contains(candidate) && !conflictingDestinations.Contains(candidate))
            .Select(candidate => new OrganizationPlanPreviewItem(
                candidate.SourceRelativePath,
                candidate.DestinationRelativePath,
                candidate.Confidence,
                candidate.Reason))
            .OrderByDescending(item => item.Confidence)
            .ThenBy(item => item.SourceRelativePath, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return new OrganizationPlanPreview(
            previewItems,
            skippedItems
                .OrderBy(item => item.RelativePath, StringComparer.OrdinalIgnoreCase)
                .ThenBy(item => item.Reason, StringComparer.Ordinal)
                .ToArray());
    }

    private static string NormalizeRelativePath(string path)
    {
        return TryNormalizeRelativePath(path, out var normalizedPath)
            ? normalizedPath
            : throw new ArgumentException("A file record contains an unsafe relative path.", nameof(path));
    }

    private static bool TryNormalizeRelativePath(string? path, out string normalizedPath)
    {
        normalizedPath = string.Empty;
        if (string.IsNullOrWhiteSpace(path) || Path.IsPathRooted(path))
        {
            return false;
        }

        var segments = path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (segments.Length == 0 || segments.Any(segment => segment is "." or ".."))
        {
            return false;
        }

        normalizedPath = Path.Combine(segments);
        return true;
    }

    private static bool TryNormalizeCategoryPath(string? categoryPath, out string[] segments)
    {
        segments = [];
        if (string.IsNullOrWhiteSpace(categoryPath) || Path.IsPathRooted(categoryPath))
        {
            return false;
        }

        segments = categoryPath.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return segments.Length > 0 && segments.All(segment => segment is not "." and not "..");
    }

    private sealed record Candidate(
        string SourceRelativePath,
        string DestinationRelativePath,
        decimal Confidence,
        string Reason);
}