namespace Atlasum.Core.Inventory;

/// <summary>
/// Describes whether a local folder can be used as a scan source.
/// </summary>
public enum ScanFolderAccessStatus
{
    Available,
    InvalidPath,
    NotFound,
    NotDirectory,
    AccessDenied
}