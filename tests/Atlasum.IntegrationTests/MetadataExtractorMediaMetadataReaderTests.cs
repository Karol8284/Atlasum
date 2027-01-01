using Atlasum.Infrastructure.FileSystem;
using SkiaSharp;

namespace Atlasum.IntegrationTests;

public sealed class MetadataExtractorMediaMetadataReaderTests
{
    [Fact]
    public void Read_MissingFile_ReturnsEmptyMetadata()
    {
        var reader = new MetadataExtractorMediaMetadataReader();
        var missingPath = Path.Combine(
            Path.GetTempPath(),
            Guid.NewGuid().ToString("N") + ".jpg");

        var metadata = reader.Read(missingPath);

        Assert.Null(metadata.CapturedAtUtc);
        Assert.Null(metadata.Camera);
        Assert.Null(metadata.Orientation);
    }

    [Fact]
    public void Read_FileAboveProbeLimit_ReturnsEmptyMetadata()
    {
        var directory = CreateTemporaryDirectory();
        var filePath = Path.Combine(directory, "large.jpg");
        try
        {
            using var stream = new FileStream(
                filePath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None);
            stream.SetLength(64 * 1024 * 1024 + 1);

            var metadata = new MetadataExtractorMediaMetadataReader()
                .Read(filePath);

            Assert.Null(metadata.CapturedAtUtc);
            Assert.Null(metadata.Camera);
            Assert.Null(metadata.Orientation);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Thumbnail_Create_ReturnsJpegWithinWidthLimit()
    {
        var directory = CreateTemporaryDirectory();
        var filePath = Path.Combine(directory, "photo.png");
        try
        {
            using var bitmap = new SKBitmap(800, 600);
            using var image = SKImage.FromBitmap(bitmap);
            using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(filePath, encoded.ToArray());

            var bytes = new LocalMediaThumbnailService()
                .Create(filePath, maximumWidth: 240);

            Assert.NotNull(bytes);
            Assert.True(bytes.Length > 0);
            using var thumbnail = SKBitmap.Decode(bytes);
            Assert.Equal(240, thumbnail.Width);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string CreateTemporaryDirectory()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            "Atlasum.Tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
