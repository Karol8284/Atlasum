using Atlasum.Core.Inventory;

namespace Atlasum.Core.Organization;

/// <summary>
/// Creates consistent filename previews while preserving the original extension.
/// </summary>
public sealed class NamingPolicy
{
    /// <summary>
    /// Suggests a date-prefixed filename from the UTC modification timestamp.
    /// </summary>
    public RenamePreview CreateDatePrefixedPreview(FileRecord file)
    {
        ArgumentNullException.ThrowIfNull(file);

        var baseName = Path.GetFileNameWithoutExtension(file.Name).Trim();
        var suggestedFileName = $"{file.LastWriteTimeUtc:yyyy-MM-dd}_{baseName}{file.Extension}";
        var validationError = ValidateFileName(suggestedFileName);

        return new RenamePreview(
            file.Name,
            suggestedFileName,
            validationError is null,
            validationError,
            "The date prefix comes from file modification metadata, not a confirmed event date.");
    }

    /// <summary>
    /// Validates one filename without reading or writing a physical path.
    /// </summary>
    public string? ValidateFileName(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return "A filename cannot be empty.";
        }

        if (!string.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal))
        {
            return "A filename must not contain a directory separator.";
        }

        if (fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            return "The filename contains characters unsupported by the operating system.";
        }

        return null;
    }
}