using Atlasum.Core.Catalog;
using Atlasum.Infrastructure.Persistence;

namespace Atlasum.IntegrationTests;

public sealed class PersonalCatalogServiceTests
{
    [Fact]
    public void CatalogOperations_PersistCategoryTagsNotesAndRelations()
    {
        var databaseDirectory = CreateTemporaryDirectory();
        var databasePath = Path.Combine(databaseDirectory, "atlasum.db");
        var sourcePath = Path.Combine(databaseDirectory, "photos", "islandia.jpg");
        var targetPath = Path.Combine(databaseDirectory, "documents", "booking.pdf");

        try
        {
            var service = new PersonalCatalogService(new SqliteCatalogRepository(databasePath));

            service.SetCategory(sourcePath, "Rodzina\\Wyjazdy");
            service.AddTag(sourcePath, "Islandia");
            service.AddTag(sourcePath, "2026");
            service.SetNote(sourcePath, "Northern coast");
            service.AddRelation(sourcePath, targetPath, "belongs-to-event");

            var entry = service.Get(sourcePath);
            var searchResults = service.Search("Islandia");

            Assert.NotNull(entry);
            Assert.Equal("Rodzina/Wyjazdy", entry.CategoryPath);
            Assert.Equal(["2026", "Islandia"], entry.Tags);
            Assert.Equal("Northern coast", entry.Note);
            Assert.Contains(entry.Relations, relation => relation.TargetPath == Path.GetFullPath(targetPath));
            Assert.Contains(searchResults, result => result.ItemPath == Path.GetFullPath(sourcePath));
        }
        finally
        {
            Directory.Delete(databaseDirectory, recursive: true);
        }
    }

    [Fact]
    public void RemovalOperations_KeepOtherMetadataThenRemoveAnEmptyEntry()
    {
        var databaseDirectory = CreateTemporaryDirectory();
        var databasePath = Path.Combine(databaseDirectory, "atlasum.db");
        var sourcePath = Path.Combine(databaseDirectory, "photos", "islandia.jpg");
        var targetPath = Path.Combine(databaseDirectory, "documents", "booking.pdf");

        try
        {
            var service = new PersonalCatalogService(new SqliteCatalogRepository(databasePath));
            service.SetCategory(sourcePath, "Rodzina/Wyjazdy");
            service.AddTag(sourcePath, "Islandia");
            service.SetNote(sourcePath, "Northern coast");
            service.AddRelation(sourcePath, targetPath, "belongs-to-event");

            var afterCategoryRemoval = service.ClearCategory(sourcePath);
            var afterTagRemoval = service.RemoveTag(sourcePath, "islandia");
            var afterNoteRemoval = service.SetNote(sourcePath, null);
            var afterRelationRemoval = service.RemoveRelation(sourcePath, targetPath, "belongs-to-event");

            Assert.NotNull(afterCategoryRemoval);
            Assert.Null(afterCategoryRemoval.CategoryPath);
            Assert.NotNull(afterTagRemoval);
            Assert.Empty(afterTagRemoval.Tags);
            Assert.NotNull(afterNoteRemoval);
            Assert.Null(afterNoteRemoval.Note);
            Assert.Null(afterRelationRemoval);
            Assert.Null(service.Get(sourcePath));
            Assert.False(service.Delete(sourcePath));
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