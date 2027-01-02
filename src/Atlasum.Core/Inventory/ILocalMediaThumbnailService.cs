namespace Atlasum.Core.Inventory;

/// <summary>
/// Produces bounded local image thumbnails without modifying source files.
/// </summary>
public interface ILocalMediaThumbnailService
{
    byte[]? Create(string absolutePath, int maximumWidth = 480);
}
