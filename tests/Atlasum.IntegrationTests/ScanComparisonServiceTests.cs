using Atlasum.Application.Dashboard;
using Atlasum.Core.Analysis;
using Atlasum.Core.Inventory;
using Atlasum.Core.Persistence;
using Atlasum.Infrastructure.Persistence;

namespace Atlasum.IntegrationTests;

public sealed class ScanComparisonServiceTests
{
    [Fact]
    public void Compare_ReturnsBoundedFileAndErrorDifferences()
    {
        var databaseDirectory = CreateTemporaryDirectory();
        var databasePath = Path.Combine(databaseDirectory, "atlasum.db");
        var olderRoot = Path.Combine(databaseDirectory, "archive");
        var repository = new SqliteScanSessionRepository(databasePath);
        var olderFile = CreateFile("old.txt", 10, DateTime.UtcNow.AddDays(-2));
        var changedFile = CreateFile("changed.txt", 10, DateTime.UtcNow.AddDays(-2));
        var newerChangedFile = changedFile with { SizeBytes = 20 };
        var older = ScanSession.Create(
            olderRoot,
            DateTime.UtcNow.AddMinutes(-4),
            DateTime.UtcNow.AddMinutes(-3),
            [olderFile, changedFile],
            [new ScanError("old.txt", "AccessDenied", "The old error")]);
        var newer = ScanSession.Create(
            olderRoot,
            DateTime.UtcNow.AddMinutes(-2),
            DateTime.UtcNow.AddMinutes(-1),
            [newerChangedFile, CreateFile("new.txt", 30, DateTime.UtcNow.AddDays(-1))],
            [new ScanError("new.txt", "Read", "The new error")]);

        try
        {
            repository.Save(older);
            repository.Save(newer);
            var service = new ScanComparisonService(repository, new SnapshotDifferenceAnalyzer());

            var result = service.Compare(older.Id, newer.Id, itemLimit: 1);

            Assert.Equal(older.Id, result.Older.ScanId);
            Assert.Equal(newer.Id, result.Newer.ScanId);
            Assert.Equal(["new.txt"], result.AddedPaths);
            Assert.Equal(["old.txt"], result.RemovedPaths);
            Assert.Equal(["changed.txt"], result.ChangedPaths);
            Assert.Single(result.AddedErrors);
            Assert.Single(result.RemovedErrors);
            Assert.False(result.HasMoreAddedPaths);
        }
        finally
        {
            Directory.Delete(databaseDirectory, recursive: true);
        }
    }

    [Fact]
    public void Compare_RejectsTheSameSession()
    {
        var databaseDirectory = CreateTemporaryDirectory();
        var databasePath = Path.Combine(databaseDirectory, "atlasum.db");
        var repository = new SqliteScanSessionRepository(databasePath);
        var session = ScanSession.Create(
            Path.Combine(databaseDirectory, "archive"),
            DateTime.UtcNow.AddMinutes(-2),
            DateTime.UtcNow.AddMinutes(-1),
            [],
            []);

        try
        {
            repository.Save(session);
            var service = new ScanComparisonService(repository, new SnapshotDifferenceAnalyzer());

            Assert.Throws<ArgumentException>(() => service.Compare(session.Id, session.Id));
        }
        finally
        {
            Directory.Delete(databaseDirectory, recursive: true);
        }
    }

    private static FileRecord CreateFile(string relativePath, long sizeBytes, DateTime lastWriteTimeUtc)
    {
        return new FileRecord(
            relativePath,
            Path.GetFileName(relativePath),
            Path.GetExtension(relativePath),
            sizeBytes,
            lastWriteTimeUtc,
            lastWriteTimeUtc,
            lastWriteTimeUtc,
            FileAttributes.Normal);
    }

    private static string CreateTemporaryDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "Atlasum.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}