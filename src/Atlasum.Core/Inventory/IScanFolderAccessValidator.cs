namespace Atlasum.Core.Inventory;

/// <summary>
/// Validates that a user-selected local path is a readable directory.
/// </summary>
public interface IScanFolderAccessValidator
{
    /// <summary>
    /// Normalizes and validates a local folder path without changing its contents.
    /// </summary>
    ScanFolderAccessResult Validate(string path);
}