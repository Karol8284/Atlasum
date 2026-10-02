using Atlasum.Core.Backup;

namespace Atlasum.Core.Tests;

public sealed class BackupVerifierTests
{
    [Fact]
    public void Verify_ReportsMissingAndMismatchedFiles()
    {
        var sourcePath = CreateTemporaryDirectory();
        var backupPath = CreateTemporaryDirectory();

        try
        {
            File.WriteAllText(Path.Combine(sourcePath, "kept.txt"), "same");
            File.WriteAllText(Path.Combine(sourcePath, "missing.txt"), "missing");
            File.WriteAllText(Path.Combine(sourcePath, "different.txt"), "source-longer");
            File.WriteAllText(Path.Combine(backupPath, "kept.txt"), "same");
            File.WriteAllText(Path.Combine(backupPath, "different.txt"), "backup");

            var result = new BackupVerifier().Verify(sourcePath, backupPath);

            Assert.Equal(3, result.SourceFileCount);
            Assert.Equal(1, result.VerifiedFileCount);
            Assert.Equal(["missing.txt"], result.MissingPaths);
            Assert.Equal(["different.txt"], result.MismatchedPaths);
        }
        finally
        {
            Directory.Delete(sourcePath, recursive: true);
            Directory.Delete(backupPath, recursive: true);
        }
    }

    [Fact]
    public void Verify_WithHash_DetectsSameSizeFilesWithDifferentContents()
    {
        var sourcePath = CreateTemporaryDirectory();
        var backupPath = CreateTemporaryDirectory();

        try
        {
            File.WriteAllText(Path.Combine(sourcePath, "same-size.txt"), "ABCD");
            File.WriteAllText(Path.Combine(backupPath, "same-size.txt"), "WXYZ");

            var result = new BackupVerifier().Verify(sourcePath, backupPath, verifyHashes: true);

            Assert.Equal(["same-size.txt"], result.MismatchedPaths);
        }
        finally
        {
            Directory.Delete(sourcePath, recursive: true);
            Directory.Delete(backupPath, recursive: true);
        }
    }

    private static string CreateTemporaryDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "Atlasum.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}