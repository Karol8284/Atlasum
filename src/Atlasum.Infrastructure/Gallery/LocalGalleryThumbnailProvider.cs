using Atlasum.Application.Dashboard;
using SkiaSharp;

namespace Atlasum.Infrastructure.Gallery;

/// <summary>
/// Decodes local images and produces bounded JPEG thumbnails.
/// </summary>
public sealed class LocalGalleryThumbnailProvider : IGalleryThumbnailProvider
{
    public GalleryThumbnailResult? CreateThumbnail(string fullPath, int width)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fullPath);
        if (width <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width));
        }

        try
        {
            using var source = SKBitmap.Decode(fullPath);
            if (source is null)
            {
                return null;
            }

            var targetWidth = Math.Min(width, source.Width);
            var targetHeight = Math.Max(1, (int)Math.Round(source.Height * ((double)targetWidth / source.Width)));
            using var scaled = source.Resize(
                new SKImageInfo(targetWidth, targetHeight),
                SKSamplingOptions.Default);
            if (scaled is null)
            {
                return null;
            }

            using var image = SKImage.FromBitmap(scaled);
            using var encoded = image.Encode(SKEncodedImageFormat.Jpeg, 82);
            return new GalleryThumbnailResult(encoded.ToArray(), "image/jpeg");
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }
}
