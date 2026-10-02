namespace Atlasum.Core.Content;

/// <summary>
/// Describes a content type inferred from a small local file signature read.
/// </summary>
public sealed record ContentTypeFinding(
    string RelativePath,
    string DeclaredExtension,
    string? DetectedContentType,
    string? SuggestedExtension,
    bool HasExtensionMismatch,
    string? Error);