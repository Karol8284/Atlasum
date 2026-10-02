using Atlasum.Application.Scanning;
using Atlasum.Core.Inventory;
using Atlasum.Infrastructure.FileSystem;
using Atlasum.Infrastructure.Persistence;

namespace Atlasum.IntegrationTests;

public sealed class ScanFolderWorkspaceServiceTests
{
    [Fact]
    public void Execute_ExistingFolderValidatesAndPersistsReadOnlyScan()
    {
        var workspaceDirectory = CreateTemporaryDirectory();
        var databaseDirectory = CreateTemporaryDirectory();
        var databasePath = Path.Combine(databaseDirectory, "atlasum.db");
        var filePath = Path.Combine(workspaceDirectory, "notes.txt");
        File.WriteAllText(filePath, "Atlasum");

        try
        {
            var sessionRepository = new SqliteScanSessionRepository(databasePath);
            var service = CreateService(sessionRepository);

            var result = service.Execute(workspaceDirectory);

            Assert.Equal(ScanFolderAccessStatus.Available, result.Access.Status);
            Assert.Equal(Path.GetFullPath(workspaceDirectory), result.Access.FullPath);
            Assert.NotNull(result.ScanResult);
            Assert.Equal(1, result.ScanResult.Report.FileCount);

            var savedSession = sessionRepository.Get(result.ScanResult.ScanId);
            Assert.NotNull(savedSession);
            Assert.Contains(savedSession.Files, file => file.RelativePath == "notes.txt");
        }
        finally
        {
            Directory.Delete(workspaceDirectory, recursive: true);
            Directory.Delete(databaseDirectory, recursive: true);
        }
    }

    [Fact]
    public void Execute_FilePathReturnsStatusWithoutStartingScan()
    {
        var workspaceDirectory = CreateTemporaryDirectory();
        var databaseDirectory = CreateTemporaryDirectory();
        var databasePath = Path.Combine(databaseDirectory, "atlasum.db");
        var filePath = Path.Combine(workspaceDirectory, "notes.txt");
        File.WriteAllText(filePath, "Atlasum");

        try
        {
            var sessionRepository = new SqliteScanSessionRepository(databasePath);
            var service = CreateService(sessionRepository);

            var result = service.Execute(filePath);

            Assert.Equal(ScanFolderAccessStatus.NotDirectory, result.Access.Status);
            Assert.Null(result.ScanResult);
            Assert.Null(sessionRepository.GetLatest());
        }
        finally
        {
            Directory.Delete(workspaceDirectory, recursive: true);
            Directory.Delete(databaseDirectory, recursive: true);
        }
    }

    private static ScanFolderWorkspaceService CreateService(SqliteScanSessionRepository sessionRepository)
    {
        return new ScanFolderWorkspaceService(
            new LocalFileSystemFolderAccessValidator(),
            new ScanWorkspaceService(new LocalFileSystemScanner(), sessionRepository));
    }

    private static string CreateTemporaryDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "Atlasum.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}