using Atlasum.Infrastructure.FileSystem;

namespace Atlasum.IntegrationTests;

public sealed class MaterializedFolderCleanerTests
{
    [Fact]
    public void MaterializedFolderCleaner_ShouldKeepOnlyNewestCopy()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var first = Path.Combine(root, "first");
            var second = Path.Combine(root, "second");
            var newest = Path.Combine(root, "newest");
            Directory.CreateDirectory(first);
            Directory.CreateDirectory(second);
            Directory.CreateDirectory(newest);

            var now = DateTime.UtcNow;
            Directory.SetLastWriteTimeUtc(first, now.AddMinutes(-3));
            Directory.SetLastWriteTimeUtc(second, now.AddMinutes(-2));
            Directory.SetLastWriteTimeUtc(newest, now.AddMinutes(-1));

            MaterializedFolderCleaner.Clean(root);

            Assert.Collection(Directory.GetDirectories(root), path => Assert.Equal(newest, path));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void MaterializedFolderCleaner_ShouldKeepSpecifiedCopy()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "older"));
            var requested = Path.Combine(root, "requested");
            Directory.CreateDirectory(requested);
            Directory.CreateDirectory(Path.Combine(root, "newer"));

            MaterializedFolderCleaner.Clean(root, "requested");

            Assert.Collection(Directory.GetDirectories(root), path => Assert.Equal(requested, path));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void MaterializedFolderCleaner_ShouldIgnoreMissingRoot()
    {
        var missingRoot = Path.Combine(Path.GetTempPath(), "Atlasum.Tests", Guid.NewGuid().ToString("N"));

        MaterializedFolderCleaner.Clean(missingRoot);

        Assert.False(Directory.Exists(missingRoot));
    }

    private static string CreateTemporaryDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "Atlasum.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
