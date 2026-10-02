using Atlasum.Core.Operations;
using Atlasum.Infrastructure.FileSystem;
using Atlasum.Infrastructure.Persistence;

namespace Atlasum.IntegrationTests;

public sealed class LocalWorkspaceOperationTests
{
    [Fact]
    public void MovePlan_ExecuteThenUndo_RestoresFileContents()
    {
        var rootPath = CreateTemporaryDirectory();
        var databasePath = Path.Combine(CreateTemporaryDirectory(), "atlasum.db");
        var incomingDirectoryPath = Directory.CreateDirectory(Path.Combine(rootPath, "incoming")).FullName;
        var familyDirectoryPath = Directory.CreateDirectory(Path.Combine(rootPath, "family")).FullName;
        var sourcePath = Path.Combine(incomingDirectoryPath, "photo.txt");
        var destinationPath = Path.Combine(familyDirectoryPath, "photo.txt");
        File.WriteAllText(sourcePath, "private family memory");

        try
        {
            var repository = new SqliteOperationPlanRepository(databasePath);
            var service = new WorkspaceOperationService(repository, new LocalWorkspaceFileSystem());
            var draft = service.CreateMovePlan(rootPath, sourcePath, destinationPath, "Organize a family item.");

            Assert.True(service.Validate(draft.Id).IsValid);
            service.Approve(draft.Id);
            service.Execute(draft.Id);

            Assert.False(File.Exists(sourcePath));
            Assert.Equal("private family memory", File.ReadAllText(destinationPath));

            service.Undo(draft.Id);

            Assert.Equal("private family memory", File.ReadAllText(sourcePath));
            Assert.False(File.Exists(destinationPath));
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
            Directory.Delete(Path.GetDirectoryName(databasePath)!, recursive: true);
        }
    }

    private static string CreateTemporaryDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "Atlasum.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}