using Atlasum.Core.Inventory;
using Atlasum.Core.ScanProfiles;
using Atlasum.Infrastructure.Persistence;

namespace Atlasum.IntegrationTests;

public sealed class ScanProfileServiceTests
{
    [Fact]
    public void Save_ThenGet_PreservesReusableScanOptions()
    {
        var databaseDirectory = CreateTemporaryDirectory();
        var databasePath = Path.Combine(databaseDirectory, "atlasum.db");
        var rootPath = Path.Combine(databaseDirectory, "family");

        try
        {
            var service = new ScanProfileService(new SqliteScanProfileRepository(databasePath));

            var saved = service.Save(
                "Family",
                rootPath,
                new ScanOptions
                {
                    IncludeHiddenAndSystemFiles = true,
                    MaximumDepth = 4,
                    ExcludedDirectoryPaths = ["cache", "temp"]
                });
            var loaded = service.Get("family");

            Assert.NotNull(loaded);
            Assert.Equal(saved.Id, loaded.Id);
            Assert.Equal(Path.GetFullPath(rootPath), loaded.RootPath);
            Assert.True(loaded.IncludeHiddenAndSystemFiles);
            Assert.Equal(4, loaded.MaximumDepth);
            Assert.Equal(["cache", "temp"], loaded.ExcludedDirectoryPaths);
            Assert.Equal("Family", Assert.Single(service.List()).Name);
        }
        finally
        {
            Directory.Delete(databaseDirectory, recursive: true);
        }
    }

    private static string CreateTemporaryDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "Atlasum.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}