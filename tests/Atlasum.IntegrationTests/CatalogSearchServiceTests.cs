using Atlasum.Application.Dashboard;
using Atlasum.Core.Catalog;
using Atlasum.Infrastructure.Persistence;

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

    private static string CreateTemporaryDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "Atlasum.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}