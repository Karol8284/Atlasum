namespace Atlasum.Application.Scanning;

/// <summary>
/// Describes the result of an optional host-native folder selection.
/// </summary>
public sealed record ScanFolderPickerResult(
    ScanFolderPickerStatus Status,
    string? FullPath,
    string? Message)
{
    /// <summary>
    /// Gets whether a folder path was selected.
    /// </summary>
    public bool IsSelected => Status == ScanFolderPickerStatus.Selected && FullPath is not null;
}

/// <summary>
/// Describes why a native folder selection did or did not produce a path.
/// </summary>
public enum ScanFolderPickerStatus
{
    Selected,
    Cancelled,
    Unsupported,
    Expired,
    Failed
}