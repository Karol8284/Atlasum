using Atlasum.ConsoleApp;
using Atlasum.Application.Scanning;
using Atlasum.Core.Catalog;
using Atlasum.Core.Operations;
using Atlasum.Core.ScanProfiles;
using Atlasum.Infrastructure.FileSystem;
using Atlasum.Infrastructure.Persistence;

namespace Atlasum.IntegrationTests;

public sealed class ConsoleApplicationPersistenceTests
{
    [Fact]
    public void RunScan_PersistsTheCompletedSession()
    {
        var rootPath = CreateTemporaryDirectory();
        var databasePath = Path.Combine(CreateTemporaryDirectory(), "atlasum.db");

        try
        {
            File.WriteAllText(Path.Combine(rootPath, "family-notes.txt"), "private notes");
            var repository = new SqliteScanSessionRepository(databasePath);
            var application = new ConsoleApplication(
                new ScanWorkspaceService(new LocalFileSystemScanner(), repository),
                new ScanSessionRecoveryService(repository),
                repository,
                new PersonalCatalogService(new SqliteCatalogRepository(databasePath)),
                new WorkspaceOperationService(
                    new SqliteOperationPlanRepository(databasePath),
                    new LocalWorkspaceFileSystem()),
                new ScanProfileService(new SqliteScanProfileRepository(databasePath)));
            using var output = new StringWriter();
            using var error = new StringWriter();

            var exitCode = application.Run(["scan", rootPath], output, error);

            Assert.Equal(0, exitCode);
            Assert.Empty(error.ToString());
            Assert.Contains("Scan ID:", output.ToString());

            var session = repository.GetLatest();
            Assert.NotNull(session);
            Assert.Equal(rootPath, session.RootPath);
            Assert.Single(session.Files);

            output.GetStringBuilder().Clear();
            Assert.Equal(0, application.Run(["recommend", "plan-preview"], output, error));
            Assert.Contains("Proposed moves: 1", output.ToString());
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
            Directory.Delete(Path.GetDirectoryName(databasePath)!, recursive: true);
        }
    }

    [Fact]
    public void RunHistoryIncomplete_ListsAndExplicitlyDiscardsOnlyTheSelectedSession()
    {
        var databaseDirectory = CreateTemporaryDirectory();
        var databasePath = Path.Combine(databaseDirectory, "atlasum.db");

        try
        {
            var repository = new SqliteScanSessionRepository(databasePath);
            var writer = repository.Begin(Path.GetTempPath(), DateTime.UnixEpoch);
            writer.Append([], [new Atlasum.Core.Inventory.ScanError("private", "UnauthorizedAccessException", "Access denied.")]);
            var application = CreateApplication(repository, databasePath);
            using var output = new StringWriter();
            using var error = new StringWriter();

            Assert.Equal(0, application.Run(["history", "incomplete"], output, error));
            Assert.Contains(writer.ScanId.ToString("D"), output.ToString());
            output.GetStringBuilder().Clear();

            Assert.Equal(0, application.Run(["history", "discard-incomplete", writer.ScanId.ToString("D"), "--confirm"], output, error));

            Assert.Contains("No files were changed", output.ToString());
            Assert.Empty(repository.ListIncomplete(10));
            writer.Dispose();
        }
        finally
        {
            Directory.Delete(databaseDirectory, recursive: true);
        }
    }

    private static ConsoleApplication CreateApplication(SqliteScanSessionRepository repository, string databasePath)
    {
        return new ConsoleApplication(
            new ScanWorkspaceService(new LocalFileSystemScanner(), repository),
            new ScanSessionRecoveryService(repository),
            repository,
            new PersonalCatalogService(new SqliteCatalogRepository(databasePath)),
            new WorkspaceOperationService(
                new SqliteOperationPlanRepository(databasePath),
                new LocalWorkspaceFileSystem()),
            new ScanProfileService(new SqliteScanProfileRepository(databasePath)));
    }

    private static string CreateTemporaryDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "Atlasum.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}