namespace Atlasum.Core.Inventory;

/// <summary>
/// Contains the normalized path and user-facing outcome of folder access validation.
/// </summary>
public sealed record ScanFolderAccessResult(
    ScanFolderAccessStatus Status,
    string? FullPath,
    string? Message)
{
    /// <summary>
    /// Gets whether the folder can be passed to a read-only scan.
    /// </summary>
    public bool IsAvailable => Status == ScanFolderAccessStatus.Available && FullPath is not null;
}