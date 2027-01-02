namespace Atlasum.Application.Dashboard;

/// <summary>
/// Reads bounded technical metadata from one local image.
/// </summary>
public interface IGalleryMetadataProvider
{
    GalleryMetadataResult Read(string fullPath);
}

/// <summary>
/// Contains read-only image dimensions and optional EXIF capture data.
/// </summary>
public sealed record GalleryMetadataResult(
    int? Width,
    int? Height,
    DateTime? CapturedAtUtc,
    string? Camera);
