using Atlasum.Core.Inventory;
using Atlasum.Core.Persistence;
using Atlasum.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;

namespace Atlasum.IntegrationTests;

public sealed class SqliteScanSessionRepositoryTests
{
    [Fact]
    public void Save_ThenGet_PreservesSessionFilesAndErrors()
    {
        var databasePath = Path.Combine(CreateTemporaryDirectory(), "atlasum.db");

        try
        {
            var session = ScanSession.Create(
                Path.GetTempPath(),
                DateTime.UnixEpoch,
                DateTime.UnixEpoch.AddMinutes(1),
                [new FileRecord("family/photo.jpg", "photo.jpg", ".jpg", 42, DateTime.UnixEpoch, DateTime.UnixEpoch, DateTime.UnixEpoch, FileAttributes.Normal)],
                [new ScanError("family/private", "UnauthorizedAccessException", "Access denied.")]);
            var repository = new SqliteScanSessionRepository(databasePath);

            repository.Save(session);

            var loaded = repository.Get(session.Id);

            Assert.NotNull(loaded);
            Assert.Equal(session.Id, loaded.Id);
            Assert.Equal(session.RootPath, loaded.RootPath);
            Assert.Equal(session.Files, loaded.Files);
            Assert.Equal(session.Errors, loaded.Errors);
            Assert.Equal(session.Id, repository.GetLatest()!.Id);
        }
        finally
        {
            var directoryPath = Path.GetDirectoryName(databasePath)!;
            Directory.Delete(directoryPath, recursive: true);
        }
    }

    [Fact]
    public void File_queries_return_summary_and_stable_page_without_loading_session()
    {
        var databasePath = Path.Combine(CreateTemporaryDirectory(), "atlasum.db");
        try
        {
            var repository = new SqliteScanSessionRepository(databasePath);
            var session = ScanSession.Create(
                Path.GetTempPath(),
                DateTime.UnixEpoch,
                DateTime.UnixEpoch.AddMinutes(1),
                [
                    new FileRecord("z-last.txt", "z-last.txt", ".txt", 30, DateTime.UnixEpoch, DateTime.UnixEpoch, DateTime.UnixEpoch, FileAttributes.Normal),
                    new FileRecord("a-first.txt", "a-first.txt", ".txt", 10, DateTime.UnixEpoch, DateTime.UnixEpoch, DateTime.UnixEpoch, FileAttributes.Normal),
                    new FileRecord("m-middle.txt", "m-middle.txt", ".txt", 20, DateTime.UnixEpoch, DateTime.UnixEpoch, DateTime.UnixEpoch, FileAttributes.Normal)
                ],
                []);
            repository.Save(session);

            var summary = repository.GetSummary(session.Id);
            Assert.NotNull(summary);
            Assert.Equal(3, summary.FileCount);
            Assert.Equal(60, summary.TotalSizeBytes);

            var page = repository.ListFiles(session.Id, skip: 1, take: 1);
            Assert.Equal(3, page.TotalCount);
            Assert.Equal("m-middle.txt", Assert.Single(page.Files).RelativePath);

            var selected = repository.GetFile(session.Id, "A-FIRST.TXT");
            Assert.NotNull(selected);
            Assert.Equal("a-first.txt", selected.RelativePath);

            using var connection = new SqliteConnection($"Data Source={databasePath};Pooling=False");
            connection.Open();
            using var planCommand = connection.CreateCommand();
            planCommand.CommandText = """
                EXPLAIN QUERY PLAN
                SELECT relative_path, name, extension, size_bytes,
                       created_time_utc, last_write_time_utc,
                       last_access_time_utc, attributes
                FROM scan_files
                WHERE scan_id = $scanId
                ORDER BY relative_path COLLATE NOCASE, relative_path COLLATE BINARY
                LIMIT 1 OFFSET 1;
                """;
            planCommand.Parameters.AddWithValue("$scanId", session.Id.ToString("D"));
            using var planReader = planCommand.ExecuteReader();
            var plan = new List<string>();
            while (planReader.Read())
            {
                plan.Add(planReader.GetString(3));
            }

            Assert.Contains(plan, detail => detail.Contains(
                "ix_scan_files_relative_path_order",
                StringComparison.Ordinal));
            Assert.DoesNotContain(plan, detail => detail.Contains(
                "USE TEMP B-TREE FOR ORDER BY",
                StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(databasePath)!, recursive: true);
        }
    }

    [Fact]
    public void File_queries_handle_case_collisions_and_unicode()
    {
        var databasePath = Path.Combine(CreateTemporaryDirectory(), "atlasum.db");
        try
        {
            var repository = new SqliteScanSessionRepository(databasePath);
            var session = ScanSession.Create(
                Path.GetTempPath(),
                DateTime.UnixEpoch,
                DateTime.UnixEpoch.AddMinutes(1),
                [
                    new FileRecord("a.txt", "a.txt", ".txt", 1, DateTime.UnixEpoch, DateTime.UnixEpoch, DateTime.UnixEpoch, FileAttributes.Normal),
                    new FileRecord("A.txt", "A.txt", ".txt", 2, DateTime.UnixEpoch, DateTime.UnixEpoch, DateTime.UnixEpoch, FileAttributes.Normal),
                    new FileRecord("Ä.txt", "Ä.txt", ".txt", 3, DateTime.UnixEpoch, DateTime.UnixEpoch, DateTime.UnixEpoch, FileAttributes.Normal)
                ],
                []);
            repository.Save(session);

            Assert.Equal("a.txt", repository.GetFile(session.Id, "a.txt")!.RelativePath);
            Assert.Equal("A.txt", repository.GetFile(session.Id, "A.txt")!.RelativePath);
            Assert.Equal("A.txt", repository.GetFile(session.Id, "a.TXT")!.RelativePath);
            Assert.Equal("Ä.txt", repository.GetFile(session.Id, "ä.TXT")!.RelativePath);
            Assert.Null(repository.GetFile(session.Id, "missing.txt"));
            Assert.Null(repository.GetFile(Guid.NewGuid(), "a.txt"));

            var first = repository.ListFiles(session.Id, skip: 0, take: 1);
            var second = repository.ListFiles(session.Id, skip: 1, take: 1);
            Assert.Equal(3, first.TotalCount);
            Assert.Equal("A.txt", Assert.Single(first.Files).RelativePath);
            Assert.Equal("a.txt", Assert.Single(second.Files).RelativePath);
            Assert.Equal(first.Files, repository.ListFiles(session.Id, skip: 0, take: 1).Files);
            Assert.Equal(second.Files, repository.ListFiles(session.Id, skip: 1, take: 1).Files);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(databasePath)!, recursive: true);
        }
    }

    [Fact]
    public void IncrementalWriter_AppendThenComplete_PublishesSessionWithoutRetainingAnIncompleteOne()
    {
        var databasePath = Path.Combine(CreateTemporaryDirectory(), "atlasum.db");

        try
        {
            var repository = new SqliteScanSessionRepository(databasePath);
            var startedAtUtc = DateTime.UnixEpoch;
            Guid scanId;

            using (var writer = repository.Begin(Path.GetTempPath(), startedAtUtc))
            {
                scanId = writer.ScanId;
                writer.Append(
                    [new FileRecord("archive/a.txt", "a.txt", ".txt", 7, startedAtUtc, startedAtUtc, startedAtUtc, FileAttributes.Normal)],
                    [new ScanError("archive/private", "UnauthorizedAccessException", "Access denied.")]);

                Assert.Null(repository.Get(scanId));
                Assert.Null(repository.GetFile(scanId, "archive/a.txt"));
                Assert.Null(repository.GetFile(scanId, "ARCHIVE/A.TXT"));
                writer.Complete(startedAtUtc.AddMinutes(1));
            }

            var session = repository.Get(scanId);
            Assert.NotNull(session);
            Assert.Single(session.Files);
            Assert.Single(session.Errors);
            Assert.NotNull(repository.GetFile(scanId, "archive/a.txt"));
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(databasePath)!, recursive: true);
        }
    }

    [Fact]
    public void IncrementalWriter_DisposeBeforeComplete_RemovesIncompleteSession()
    {
        var databasePath = Path.Combine(CreateTemporaryDirectory(), "atlasum.db");

        try
        {
            var repository = new SqliteScanSessionRepository(databasePath);
            Guid scanId;

            using (var writer = repository.Begin(Path.GetTempPath(), DateTime.UnixEpoch))
            {
                scanId = writer.ScanId;
                writer.Append(
                    [new FileRecord("a.txt", "a.txt", ".txt", 1, DateTime.UnixEpoch, DateTime.UnixEpoch, DateTime.UnixEpoch, FileAttributes.Normal)],
                    []);
            }

            Assert.Null(repository.Get(scanId));
            Assert.Null(repository.GetLatest());
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(databasePath)!, recursive: true);
        }
    }

    [Fact]
    public void IncompleteSession_CanBeListedAndExplicitlyDiscarded()
    {
        var databasePath = Path.Combine(CreateTemporaryDirectory(), "atlasum.db");

        try
        {
            var repository = new SqliteScanSessionRepository(databasePath);
            var writer = repository.Begin(Path.GetTempPath(), DateTime.UnixEpoch);
            writer.Append(
                [new FileRecord("a.txt", "a.txt", ".txt", 7, DateTime.UnixEpoch, DateTime.UnixEpoch, DateTime.UnixEpoch, FileAttributes.Normal)],
                [new ScanError("private", "UnauthorizedAccessException", "Access denied.")]);

            var incompleteSession = Assert.Single(repository.ListIncomplete(10));

            Assert.Equal(writer.ScanId, incompleteSession.Id);
            Assert.Equal(1, incompleteSession.FileCount);
            Assert.Equal(7, incompleteSession.TotalSizeBytes);
            Assert.Equal(1, incompleteSession.ErrorCount);
            Assert.True(repository.DiscardIncomplete(writer.ScanId));
            Assert.Empty(repository.ListIncomplete(10));
            writer.Dispose();
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(databasePath)!, recursive: true);
        }
    }

    [Fact]
    public void Constructor_UpgradesExistingSessionSchemaForIncrementalWrites()
    {
        var databasePath = Path.Combine(CreateTemporaryDirectory(), "atlasum.db");

        try
        {
            using (var connection = new SqliteConnection($"Data Source={databasePath};Pooling=False"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    CREATE TABLE scan_sessions (
                        id TEXT NOT NULL PRIMARY KEY,
                        root_path TEXT NOT NULL,
                        started_at_utc TEXT NOT NULL,
                        completed_at_utc TEXT NOT NULL
                    );
                    CREATE TABLE scan_files (
                        scan_id TEXT NOT NULL,
                        relative_path TEXT NOT NULL,
                        name TEXT NOT NULL,
                        extension TEXT NOT NULL,
                        size_bytes INTEGER NOT NULL,
                        created_time_utc TEXT NOT NULL,
                        last_write_time_utc TEXT NOT NULL,
                        last_access_time_utc TEXT NOT NULL,
                        attributes INTEGER NOT NULL,
                        PRIMARY KEY (scan_id, relative_path),
                        FOREIGN KEY (scan_id) REFERENCES scan_sessions(id) ON DELETE CASCADE
                    );
                    CREATE TABLE scan_errors (
                        id INTEGER PRIMARY KEY AUTOINCREMENT,
                        scan_id TEXT NOT NULL,
                        path TEXT NOT NULL,
                        error_type TEXT NOT NULL,
                        message TEXT NOT NULL,
                        FOREIGN KEY (scan_id) REFERENCES scan_sessions(id) ON DELETE CASCADE
                    );
                    """;
                command.ExecuteNonQuery();
            }

            var repository = new SqliteScanSessionRepository(databasePath);
            using var writer = repository.Begin(Path.GetTempPath(), DateTime.UnixEpoch);
            writer.Complete(DateTime.UnixEpoch.AddSeconds(1));

            Assert.NotNull(repository.Get(writer.ScanId));
        }
        finally
        {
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