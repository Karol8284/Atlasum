using Atlasum.Infrastructure.FileSystem;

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
