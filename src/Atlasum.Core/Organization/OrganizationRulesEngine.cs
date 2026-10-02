using Atlasum.Core.Inventory;

namespace Atlasum.Core.Organization;

/// <summary>
/// Produces transparent technical organization suggestions without modifying user files.
/// </summary>
public sealed class OrganizationRulesEngine
{
    /// <summary>
    /// Suggests broad categories based on extensions and marks temporary files for manual review.
    /// </summary>
    public IReadOnlyList<OrganizationRecommendation> Analyze(IEnumerable<FileRecord> files)
    {
        ArgumentNullException.ThrowIfNull(files);

        var recommendations = new List<OrganizationRecommendation>();

        foreach (var file in files)
        {
            if (IsTemporaryFile(file.Name, file.Extension))
            {
                recommendations.Add(new OrganizationRecommendation(
                    "ReviewTemporaryFile",
                    file.RelativePath,
                    "Do uporządkowania/Pliki tymczasowe",
                    0.95m,
                    "The file name or extension is commonly used for temporary or backup working data."));
                continue;
            }

            var categoryPath = GetTechnicalCategory(file.Extension);
            if (categoryPath is not null)
            {
                recommendations.Add(new OrganizationRecommendation(
                    "TechnicalCategory",
                    file.RelativePath,
                    categoryPath,
                    0.70m,
                    $"The {file.Extension.ToLowerInvariant()} extension maps to the suggested technical category."));
            }
        }

        return recommendations
            .OrderByDescending(recommendation => recommendation.Confidence)
            .ThenBy(recommendation => recommendation.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static string? GetTechnicalCategory(string extension)
    {
        return extension.ToLowerInvariant() switch
        {
            ".jpg" or ".jpeg" or ".png" or ".gif" or ".webp" or ".heic" or ".raw" => "Media/Images",
            ".mp4" or ".mkv" or ".mov" or ".avi" or ".webm" => "Media/Video",
            ".mp3" or ".wav" or ".flac" or ".m4a" or ".ogg" => "Media/Audio",
            ".pdf" or ".doc" or ".docx" or ".odt" or ".txt" or ".md" => "Documents",
            ".xls" or ".xlsx" or ".csv" or ".ods" => "Documents/Spreadsheets",
            ".zip" or ".7z" or ".rar" or ".tar" or ".gz" => "Archives",
            ".cs" or ".csproj" or ".sln" or ".slnx" or ".ts" or ".tsx" or ".js" or ".json" => "Projects/Source",
            _ => null
        };
    }

    private static bool IsTemporaryFile(string name, string extension)
    {
        return name.StartsWith("~$", StringComparison.Ordinal)
            || extension.Equals(".tmp", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".temp", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".bak", StringComparison.OrdinalIgnoreCase);
    }
}