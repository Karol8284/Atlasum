using Atlasum.Core.Catalog;
using Atlasum.Infrastructure.Persistence;

namespace Atlasum.IntegrationTests;

public sealed class CatalogSavedViewTests
{
    [Fact]
    public void SearchFilter_MatchesCategoryDescendantsTagsAndRelationTypes()
    {
        var databaseDirectory = CreateTemporaryDirectory();
        var databasePath = Path.Combine(databaseDirectory, "atlasum.db");
        var islandiaPath = Path.Combine(databaseDirectory, "photos", "islandia.jpg");
        var homePath = Path.Combine(databaseDirectory, "documents", "receipt.pdf");

        try
        {
            var service = new PersonalCatalogService(new SqliteCatalogRepository(databasePath));
            service.SetCategory(islandiaPath, "Photos/Trips");
            service.AddTag(islandiaPath, "Islandia");
            service.AddRelation(islandiaPath, homePath, "belongs-to-event");
            service.SetCategory(homePath, "Documents");
            service.AddTag(homePath, "Home");
            service.AddRelation(homePath, islandiaPath, "references");

            Assert.Contains(service.Search(new CatalogSearchFilter(CategoryPath: "Photos")), entry => entry.ItemPath == Path.GetFullPath(islandiaPath));
            Assert.Single(service.Search(new CatalogSearchFilter(Tag: "home")));
            Assert.Equal(Path.GetFullPath(islandiaPath), Assert.Single(service.Search(new CatalogSearchFilter(RelationType: "belongs-to-event"))).ItemPath);
        }
        finally
        {
            Directory.Delete(databaseDirectory, recursive: true);
        }
    }

    [Fact]
    public void CatalogViewService_PersistsListsAndDeletesNamedView()
    {
        var databaseDirectory = CreateTemporaryDirectory();
        var databasePath = Path.Combine(databaseDirectory, "atlasum.db");

        try
        {
            var repository = new SqliteCatalogRepository(databasePath);
            var service = new CatalogViewService(repository);
            var saved = service.Save("Wyjazdy", new CatalogSearchFilter(Tag: "Islandia"));

            var listed = Assert.Single(service.List());
            Assert.Equal(saved.Id, listed.Id);
            Assert.Equal("Islandia", listed.Filter.Tag);
            Assert.Throws<InvalidOperationException>(() => service.Save("wyjazdy", new CatalogSearchFilter(Text: "other")));

            Assert.True(service.Delete(saved.Id));
            Assert.Empty(service.List());
            Assert.False(service.Delete(saved.Id));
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