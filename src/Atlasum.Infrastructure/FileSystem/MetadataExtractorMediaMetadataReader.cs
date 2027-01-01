using Atlasum.Core.Inventory;
using MetadataExtractor;
using MetadataExtractor.Formats.Exif;

namespace Atlasum.Infrastructure.FileSystem;

public sealed class MetadataExtractorMediaMetadataReader : IMediaMetadataReader
{
    private const long MaximumMetadataProbeBytes = 64 * 1024 * 1024;

    public MediaMetadata Read(string absolutePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(absolutePath);

        try
        {
            var fileInfo = new FileInfo(absolutePath);
            if (!fileInfo.Exists || fileInfo.Length > MaximumMetadataProbeBytes)
            {
                return new MediaMetadata(null, null, null);
            }

            using var stream = fileInfo.OpenRead();
            var directories = ImageMetadataReader.ReadMetadata(stream);

            var exifIfd0 = directories
                .OfType<ExifIfd0Directory>()
                .FirstOrDefault();
            var exifSubIfd = directories
                .OfType<ExifSubIfdDirectory>()
                .FirstOrDefault();

            DateTime? capturedAt = null;
            if (exifSubIfd is not null &&
                exifSubIfd.TryGetDateTime(
                    ExifDirectoryBase.TagDateTimeOriginal,
                    out var capturedAtValue))
            {
                capturedAt = capturedAtValue;
            }

            var make = exifIfd0?.GetDescription(
                ExifDirectoryBase.TagMake);
            var model = exifIfd0?.GetDescription(
                ExifDirectoryBase.TagModel);
            var camera = BuildCamera(make, model);

            int? orientation = null;
            if (exifIfd0 is not null &&
                exifIfd0.TryGetInt32(
                    ExifDirectoryBase.TagOrientation,
                    out var orientationValue))
            {
                orientation = orientationValue;
            }

            return new MediaMetadata(
                capturedAt.HasValue
                    ? DateTime.SpecifyKind(capturedAt.Value, DateTimeKind.Utc)
                    : null,
                camera,
                orientation);
        }
        catch (Exception exception) when (
            exception is IOException
            or UnauthorizedAccessException
            or System.Security.SecurityException
            or MetadataException)
        {
            return new MediaMetadata(null, null, null);
        }
    }

    private static string? BuildCamera(string? make, string? model)
    {
        if (string.IsNullOrWhiteSpace(make))
        {
            return string.IsNullOrWhiteSpace(model) ? null : model.Trim();
        }
        if (string.IsNullOrWhiteSpace(model))
        {
            return make.Trim();
        }

        var makeTrimmed = make.Trim();
        var modelTrimmed = model.Trim();
        return modelTrimmed.StartsWith(
            makeTrimmed,
            StringComparison.OrdinalIgnoreCase)
            ? modelTrimmed
            : $"{makeTrimmed} {modelTrimmed}";
    }
}
