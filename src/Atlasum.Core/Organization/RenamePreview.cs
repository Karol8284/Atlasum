namespace Atlasum.Core.Organization;

/// <summary>
/// Presents a proposed name without changing the source item.
/// </summary>
public sealed record RenamePreview(
    string SourceFileName,
    string SuggestedFileName,
    bool IsValid,
    string? ValidationError,
    string Reason);