using Atlasum.Core.Inventory;
using SkiaSharp;

namespace Atlasum.Infrastructure.FileSystem;

public sealed class LocalMediaThumbnailService : ILocalMediaThumbnailService
{
    private const long MaximumSourceBytes = 64 * 1024 * 1024;

    public byte[]? Create(string absolutePath, int maximumWidth = 480)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(absolutePath);
        if (maximumWidth is <= 0 or > 1_920)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maximumWidth),
                "Thumbnail width must be between 1 and 1920.");
        }

        try
        {
            var fileInfo = new FileInfo(absolutePath);
            if (!fileInfo.Exists || fileInfo.Length > MaximumSourceBytes)
            {
                return null;
            }

            using var source = SKBitmap.Decode(absolutePath);
            if (source is null)
            {
                return null;
            }

            var width = Math.Min(maximumWidth, source.Width);
            if (width <= 0)
            {
                return null;
            }

            var height = (int)Math.Round(
                source.Height * (width / (double)source.Width));
            if (height <= 0)
            {
                height = 1;
            }

            using var resized = source.Resize(
                new SKImageInfo(width, height),
                SKSamplingOptions.Default);
            if (resized is null)
            {
                return null;
            }

            using var image = SKImage.FromBitmap(resized);
            using var encoded = image.Encode(
                SKEncodedImageFormat.Jpeg,
                78);
            return encoded?.ToArray();
        }
        catch (Exception exception) when (
            exception is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or InvalidOperationException
            or System.Security.SecurityException)
        {
            return null;
        }
    }
}
