using Atlasum.Core.Content;
using Atlasum.Core.Inventory;

namespace Atlasum.Core.Tests;

public sealed class FileSignatureAnalyzerTests
{
    [Fact]
    public void Analyze_DetectsJpegWithMismatchedExtension()
    {
        var rootPath = CreateTemporaryDirectory();
        var relativePath = "family-photo.txt";
        File.WriteAllBytes(Path.Combine(rootPath, relativePath), [0xFF, 0xD8, 0xFF, 0xE0]);

        try
        {
            var findings = new FileSignatureAnalyzer().Analyze(rootPath, [CreateFile(relativePath, ".txt")]);

            var finding = Assert.Single(findings);
            Assert.Equal("JPEG image", finding.DetectedContentType);
            Assert.Equal(".jpg", finding.SuggestedExtension);
            Assert.True(finding.HasExtensionMismatch);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    private static FileRecord CreateFile(string relativePath, string extension)
    {
        return new FileRecord(
            relativePath,
            Path.GetFileName(relativePath),
            extension,
            4,
            DateTime.UnixEpoch,
            DateTime.UnixEpoch,
            DateTime.UnixEpoch,
            FileAttributes.Normal);
    }

    private static string CreateTemporaryDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "Atlasum.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}