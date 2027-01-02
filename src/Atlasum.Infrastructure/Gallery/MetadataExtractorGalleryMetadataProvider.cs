using Atlasum.Application.Dashboard;
using MetadataExtractor;
using MetadataExtractor.Formats.Exif;

namespace Atlasum.Infrastructure.Gallery;

/// <summary>
/// Reads image dimensions and selected EXIF metadata with a mature parser.
/// </summary>
public sealed class MetadataExtractorGalleryMetadataProvider : IGalleryMetadataProvider
{
    public GalleryMetadataResult Read(string fullPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fullPath);

        try
        {
            var directories = ImageMetadataReader.ReadMetadata(fullPath);
            var subIfd = directories.OfType<ExifSubIfdDirectory>().FirstOrDefault();
            var ifd0 = directories.OfType<ExifIfd0Directory>().FirstOrDefault();

            int? width = null;
            int? height = null;
            if (subIfd is not null)
            {
                if (subIfd.TryGetInt32(ExifDirectoryBase.TagExifImageWidth, out var exifWidth))
                {
                    width = exifWidth;
                }
                if (subIfd.TryGetInt32(ExifDirectoryBase.TagExifImageHeight, out var exifHeight))
                {
                    height = exifHeight;
                }
            }

            DateTime? capturedAtUtc = null;
            if (subIfd is not null
                && subIfd.TryGetDateTime(ExifDirectoryBase.TagDateTimeOriginal, out var capturedAt))
            {
                capturedAtUtc = capturedAt.ToUniversalTime();
            }

            var model = ifd0?.GetDescription(ExifDirectoryBase.TagModel)?.Trim();
            var make = ifd0?.GetDescription(ExifDirectoryBase.TagMake)?.Trim();
            var camera = string.Join(" ",
                new[] { make?.Trim(), model?.Trim() }
                    .Where(value => !string.IsNullOrWhiteSpace(value)));
            if (string.IsNullOrWhiteSpace(camera))
            {
                camera = null;
            }

            return new GalleryMetadataResult(width, height, capturedAtUtc, camera);
        }
        catch (IOException)
        {
            return new GalleryMetadataResult(null, null, null, null);
        }
        catch (UnauthorizedAccessException)
        {
            return new GalleryMetadataResult(null, null, null, null);
        }
        catch (ImageProcessingException)
        {
            return new GalleryMetadataResult(null, null, null, null);
        }
    }
}
