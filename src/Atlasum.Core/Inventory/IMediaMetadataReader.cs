namespace Atlasum.Core.Inventory;

/// <summary>
/// Reads optional media metadata without opening or modifying the source file.
/// </summary>
public interface IMediaMetadataReader
{
    MediaMetadata Read(string absolutePath);
}

/// <summary>
/// Contains bounded metadata useful for a local photo/video catalog.
/// </summary>
public sealed record MediaMetadata(
    DateTime? CapturedAtUtc,
    string? Camera,
    int? Orientation);
