namespace Atlasum.Application.Dashboard;

/// <summary>
/// Creates bounded thumbnails for one already validated local image.
/// </summary>
public interface IGalleryThumbnailProvider
{
    /// <summary>
    /// Returns a JPEG thumbnail or <see langword="null"/> when the image cannot be decoded.
    /// </summary>
    GalleryThumbnailResult? CreateThumbnail(string fullPath, int width);
}

/// <summary>
/// Contains one read-only thumbnail payload.
/// </summary>
public sealed record GalleryThumbnailResult(byte[] Content, string ContentType);
