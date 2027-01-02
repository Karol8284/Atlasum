using Atlasum.Application.Dashboard;
using Atlasum.Core.Catalog;
using Atlasum.Infrastructure.Persistence;
using Atlasum.Core.Inventory;

namespace Atlasum.IntegrationTests;

public sealed class CatalogSearchServiceTests
{
    [Fact]
    public void Search_ReturnsMetadataWhenQueryMatchesRelationTarget()
    {
        var databaseDirectory = CreateTemporaryDirectory();
        var databasePath = Path.Combine(databaseDirectory, "atlasum.db");
        var sourcePath = Path.Combine(databaseDirectory, "photos", "islandia.jpg");
        var targetPath = Path.Combine(databaseDirectory, "documents", "booking.pdf");

        try
        {
            var catalogService = new PersonalCatalogService(new SqliteCatalogRepository(databasePath));
            catalogService.SetCategory(sourcePath, "Rodzina/Wyjazdy");
            catalogService.AddTag(sourcePath, "Islandia");
            catalogService.SetNote(sourcePath, "Northern coast");
            catalogService.AddRelation(sourcePath, targetPath, "belongs-to-event");

            var searchService = new CatalogSearchService(catalogService);
            var results = searchService.Search("booking.pdf");

            var result = Assert.Single(results);
            Assert.Equal(Path.GetFullPath(sourcePath), result.ItemPath);
            Assert.Equal("Rodzina/Wyjazdy", result.CategoryPath);
            Assert.Equal("Northern coast", result.Note);
            Assert.Equal(["Islandia"], result.Tags);
            var relation = Assert.Single(result.Relations);
            Assert.Equal(Path.GetFullPath(targetPath), relation.TargetPath);
            Assert.Equal("belongs-to-event", relation.RelationType);
        }
        finally
        {
            Directory.Delete(databaseDirectory, recursive: true);
        }
    }

    [Fact]
    public void Search_FiltersOfflineCatalogItemsByKnownDisk()
    {
        var databaseDirectory = CreateTemporaryDirectory();
        var databasePath = Path.Combine(databaseDirectory, "atlasum.db");
        var offlineRoot = Path.Combine(databaseDirectory, "offline");
        var onlineRoot = Path.Combine(databaseDirectory, "online");
        var offlinePath = Path.Combine(offlineRoot, "photos", "offline.jpg");
        var onlinePath = Path.Combine(onlineRoot, "photos", "online.jpg");
        Directory.CreateDirectory(offlineRoot);
        Directory.CreateDirectory(onlineRoot);

        try
        {
            var catalogService = new PersonalCatalogService(
                new SqliteCatalogRepository(databasePath));
            catalogService.SetNote(offlinePath, "Offline family photo");
            catalogService.SetNote(onlinePath, "Online family photo");

            var offlineDisk = new ArchiveDisk(
                Guid.NewGuid(),
                "offline-stable-id",
                "HDD Offline",
                1_000,
                "A1B2C3D4",
                DateTime.UtcNow,
                offlineRoot);
            var diskCatalog = new StubArchiveDiskCatalog([
                offlineDisk,
                new ArchiveDisk(
                    Guid.NewGuid(),
                    "online-stable-id",
                    "HDD Online",
                    1_000,
                    "E1B2C3D4",
                    DateTime.UtcNow,
                    onlineRoot)
            ]);
            var searchService = new CatalogSearchService(catalogService, diskCatalog);

            var results = searchService.Search(
                new CatalogSearchFilter(
                    Availability: CatalogSearchAvailability.Offline));

            var result = Assert.Single(results);
            Assert.Equal(offlinePath, result.ItemPath);
            Assert.Equal(CatalogSearchAvailability.Offline, result.Availability);
            Assert.Equal("HDD Offline", result.DiskLabel);
        }
        finally
        {
            Directory.Delete(databaseDirectory, recursive: true);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Search_ReturnsEmptyForBlankQuery(string? query)
    {
        var databaseDirectory = CreateTemporaryDirectory();
        var databasePath = Path.Combine(databaseDirectory, "atlasum.db");

        try
        {
            var searchService = new CatalogSearchService(
                new PersonalCatalogService(new SqliteCatalogRepository(databasePath)));

            Assert.Empty(searchService.Search(query));
        }
        finally
        {
            Directory.Delete(databaseDirectory, recursive: true);
        }
    }

    private sealed class StubArchiveDiskCatalog(IReadOnlyList<ArchiveDisk> disks) : IArchiveDiskCatalog
    {
        public IReadOnlyList<ArchiveDisk> List() => disks;

        public ArchiveDiskStatus GetStatus(ArchiveDisk disk)
        {
            var availability = disk.Label.Contains("Offline", StringComparison.OrdinalIgnoreCase)
                ? ArchiveDiskAvailability.Offline
                : ArchiveDiskAvailability.Online;
            return new ArchiveDiskStatus(disk, disk.KnownRootPath, availability);
        }
    }

    private static string CreateTemporaryDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "Atlasum.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}