using Atlasum.Core.Operations;
using Atlasum.Infrastructure.Persistence;

namespace Atlasum.IntegrationTests;

public sealed class SqliteOperationPlanRepositoryTests
{
    [Fact]
    public void Save_ThenGet_PreservesThePlanAndItsJournal()
    {
        var databaseDirectory = CreateTemporaryDirectory();
        var databasePath = Path.Combine(databaseDirectory, "atlasum.db");
        var rootPath = Path.Combine(databaseDirectory, "workspace");
        var sourcePath = Path.Combine(rootPath, "incoming.txt");
        var destinationPath = Path.Combine(rootPath, "organized.txt");
        var plan = new WorkspaceOperationPlan(
            Guid.NewGuid(),
            WorkspaceOperationType.Move,
            rootPath,
            sourcePath,
            destinationPath,
            new PathState(true, false, 64, DateTime.UnixEpoch, FileAttributes.Normal),
            "Organize an incoming file.",
            DateTime.UnixEpoch,
            OperationPlanStatus.Validated);

        try
        {
            var repository = new SqliteOperationPlanRepository(databasePath);
            repository.Save(plan);
            repository.AddJournalEntry(new OperationJournalEntry(plan.Id, DateTime.UnixEpoch, "Validated", "The plan is safe."));

            var loadedPlan = repository.Get(plan.Id);
            var journal = repository.GetJournal(plan.Id);

            Assert.Equal(plan, loadedPlan);
            Assert.Equal(plan, Assert.Single(repository.ListRecent(1)));
            Assert.Equal("Validated", Assert.Single(journal).EventType);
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