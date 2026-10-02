using Atlasum.Core.Inventory;
using Atlasum.Infrastructure.FileSystem;

namespace Atlasum.IntegrationTests;

public sealed class LocalFileSystemScannerTests
{
    [Fact]
    public void Scan_FindsFilesRecursively()
    {
        var rootPath = CreateTemporaryDirectory();

        try
        {
            var photosPath = Directory.CreateDirectory(Path.Combine(rootPath, "photos")).FullName;
            File.WriteAllText(Path.Combine(photosPath, "friends.jpg"), "abc");
            File.WriteAllBytes(Path.Combine(rootPath, "notes.txt"), [1, 2, 3, 4]);

            var scanner = new LocalFileSystemScanner();
            var events = scanner.Scan(rootPath).ToArray();
            var files = events.OfType<FileDiscovered>().Select(scanEvent => scanEvent.File).ToArray();

            Assert.Empty(events.OfType<ScanFailed>());
            Assert.Equal(2, files.Length);
            Assert.Contains(files, file => file.RelativePath == Path.Combine("photos", "friends.jpg") && file.SizeBytes == 3);
            Assert.Contains(files, file => file.RelativePath == "notes.txt" && file.SizeBytes == 4);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact]
    public void Scan_ThrowsWhenRootDoesNotExist()
    {
        var scanner = new LocalFileSystemScanner();
        var missingPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));

        Assert.Throws<DirectoryNotFoundException>(() => scanner.Scan(missingPath).ToArray());
    }

    [Fact]
    public void Scan_ExcludesConfiguredDirectoriesAndHonorsMaximumDepth()
    {
        var rootPath = CreateTemporaryDirectory();

        try
        {
            var includedDirectoryPath = Directory.CreateDirectory(Path.Combine(rootPath, "included")).FullName;
            var nestedDirectoryPath = Directory.CreateDirectory(Path.Combine(includedDirectoryPath, "nested")).FullName;
            var excludedDirectoryPath = Directory.CreateDirectory(Path.Combine(rootPath, "excluded")).FullName;
            File.WriteAllText(Path.Combine(includedDirectoryPath, "included.txt"), "included");
            File.WriteAllText(Path.Combine(nestedDirectoryPath, "nested.txt"), "nested");
            File.WriteAllText(Path.Combine(excludedDirectoryPath, "excluded.txt"), "excluded");
            var scanner = new LocalFileSystemScanner();

            var files = scanner.Scan(
                    rootPath,
                    new ScanOptions
                    {
                        ExcludedDirectoryPaths = ["excluded"],
                        MaximumDepth = 1
                    })
                .OfType<FileDiscovered>()
                .Select(scanEvent => scanEvent.File.RelativePath)
                .ToArray();

            Assert.Contains(Path.Combine("included", "included.txt"), files);
            Assert.DoesNotContain(Path.Combine("included", "nested", "nested.txt"), files);
            Assert.DoesNotContain(Path.Combine("excluded", "excluded.txt"), files);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    private static string CreateTemporaryDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "Atlasum.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}