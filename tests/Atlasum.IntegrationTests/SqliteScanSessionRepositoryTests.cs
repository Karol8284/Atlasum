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
                WHERE scan_id = $scanId AND is_deleted = 0
                  AND EXISTS (
                      SELECT 1 FROM scan_sessions
                      WHERE id = $scanId AND is_completed = 1 AND base_scan_id IS NULL)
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

            var next = ScanSession.Create(
                session.RootPath,
                DateTime.UnixEpoch.AddMinutes(2),
                DateTime.UnixEpoch.AddMinutes(3),
                session.Files,
                []);
            repository.Save(next);
            Assert.Equal("a.txt", repository.GetFile(next.Id, "a.txt")!.RelativePath);
            Assert.Equal("A.txt", repository.GetFile(next.Id, "A.txt")!.RelativePath);
            Assert.Equal("A.txt", repository.GetFile(next.Id, "a.TXT")!.RelativePath);
            Assert.Equal("Ä.txt", repository.GetFile(next.Id, "ä.TXT")!.RelativePath);
            Assert.Equal("A.txt", Assert.Single(repository.ListFiles(next.Id, 0, 1).Files).RelativePath);
            Assert.Equal("a.txt", Assert.Single(repository.ListFiles(next.Id, 1, 1).Files).RelativePath);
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
    public void IncrementalWriter_StoresOnlyChangesAndResolvesTheEffectiveSnapshot()
    {
        var databasePath = Path.Combine(CreateTemporaryDirectory(), "atlasum.db");
        var rootPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));

        try
        {
            var repository = new SqliteScanSessionRepository(databasePath);
            var startedAtUtc = DateTime.UnixEpoch;
            var unchanged = CreateFile("unchanged.txt", 10);
            var removed = CreateFile("removed.txt", 20);
            var changed = CreateFile("changed.txt", 30);
            var changedNow = changed with
            {
                SizeBytes = 35,
                LastWriteTimeUtc = startedAtUtc.AddMinutes(1)
            };
            var added = CreateFile("added.txt", 40);
            var metadataOnly = CreateFile("metadata.txt", 50);
            var metadataOnlyNow = metadataOnly with
            {
                Attributes = FileAttributes.ReadOnly
            };
            Guid initialScanId;
            Guid incrementalScanId;

            using (var initialWriter = repository.Begin(rootPath, startedAtUtc))
            {
                initialScanId = initialWriter.ScanId;
                initialWriter.Append(
                    [unchanged, removed, changed, metadataOnly],
                    []);
                initialWriter.Complete(startedAtUtc.AddSeconds(30));
            }

            using (var incrementalWriter = repository.Begin(
                       rootPath,
                       startedAtUtc.AddMinutes(1)))
            {
                incrementalScanId = incrementalWriter.ScanId;
                incrementalWriter.Append(
                    [unchanged, changedNow, added, metadataOnlyNow],
                    []);
                incrementalWriter.Complete(startedAtUtc.AddMinutes(2));
            }

            var effective = repository.Get(incrementalScanId);
            Assert.NotNull(effective);
            Assert.Equal(
                ["added.txt", "changed.txt", "metadata.txt", "unchanged.txt"],
                effective.Files
                    .Select(file => file.RelativePath)
                    .OrderBy(path => path, StringComparer.OrdinalIgnoreCase));
            Assert.Equal(35, effective.Files.Single(file => file.RelativePath == "changed.txt").SizeBytes);
            Assert.Equal(
                FileAttributes.ReadOnly,
                effective.Files.Single(
                    file => file.RelativePath == "metadata.txt").Attributes);
            Assert.Equal(unchanged, repository.GetFile(incrementalScanId, "unchanged.txt"));
            Assert.Null(repository.GetFile(incrementalScanId, "removed.txt"));
            Assert.Equal(4, repository.ListFiles(incrementalScanId, 0, 10).TotalCount);
            Assert.Equal(135, repository.GetSummary(incrementalScanId)!.TotalSizeBytes);
            Assert.Equal(4, repository.Get(initialScanId)!.Files.Count);

            using var connection = new SqliteConnection(
                $"Data Source={databasePath};Mode=ReadOnly;Pooling=False");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT relative_path, is_deleted
                FROM scan_files
                WHERE scan_id = $scanId
                ORDER BY relative_path;
                """;
            command.Parameters.AddWithValue("$scanId", incrementalScanId.ToString("D"));
            using var reader = command.ExecuteReader();
            var persistedChanges = new List<(string Path, bool IsDeleted)>();
            while (reader.Read())
            {
                persistedChanges.Add((reader.GetString(0), reader.GetInt32(1) == 1));
            }

            Assert.Equal(
                [
                    ("added.txt", false),
                    ("changed.txt", false),
                    ("metadata.txt", false),
                    ("removed.txt", true)
                ],
                persistedChanges);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(databasePath)!, recursive: true);
        }
    }

    [Theory]
    [InlineData(3)]
    [InlineData(1)]
    [InlineData(0)]
    public void OverlappingWriters_RebaseAtCompletionAndPreserveLatestBaselineOnErrors(
        int siblingCompletionSeconds)
    {
        var databasePath = Path.Combine(CreateTemporaryDirectory(), "atlasum.db");
        var rootPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));

        try
        {
            var repository = new SqliteScanSessionRepository(databasePath);
            var original = CreateFile("original.txt", 10);
            using (var initial = repository.Begin(rootPath, DateTime.UnixEpoch))
            {
                initial.Append([original], []);
                initial.Complete(DateTime.UnixEpoch.AddSeconds(1));
            }

            using var later = repository.Begin(rootPath, DateTime.UnixEpoch);
            using var sibling = new SqliteScanSessionRepository(databasePath)
                .Begin(rootPath, DateTime.UnixEpoch);
            sibling.Append([original, CreateFile("sibling.txt", 20)], []);
            sibling.Complete(DateTime.UnixEpoch.AddSeconds(siblingCompletionSeconds));
            later.Append(
                [original, CreateFile("later.txt", 30)],
                [new ScanError("private", "UnauthorizedAccessException", "Access denied.")]);
            later.Complete(DateTime.UnixEpoch.AddMinutes(4));

            Assert.Equal(
                ["later.txt", "original.txt", "sibling.txt"],
                repository.Get(later.ScanId)!.Files.Select(file => file.RelativePath));
            Assert.Equal(2, repository.Get(sibling.ScanId)!.Files.Count);
            using var connection = new SqliteConnection(
                $"Data Source={databasePath};Mode=ReadOnly;Pooling=False");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT base_scan_id FROM scan_sessions WHERE id = $id;";
            command.Parameters.AddWithValue("$id", later.ScanId.ToString("D"));
            Assert.Equal(sibling.ScanId.ToString("D"), command.ExecuteScalar());
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(databasePath)!, recursive: true);
        }
    }

    [Fact]
    public void IncrementalWriter_ExtendsCurrentLineageAcrossLegacyTipsAndReversedTimestamps()
    {
        var databasePath = Path.Combine(CreateTemporaryDirectory(), "atlasum.db");
        var rootPath = Path.GetTempPath();

        try
        {
            var repository = new SqliteScanSessionRepository(databasePath);
            var older = ScanSession.Create(rootPath, DateTime.UnixEpoch,
                DateTime.UnixEpoch.AddSeconds(10), [CreateFile("older.txt", 10)], []);
            var newer = ScanSession.Create(rootPath, DateTime.UnixEpoch,
                DateTime.UnixEpoch.AddSeconds(11), [CreateFile("newer.txt", 20)], []);
            repository.Save(older);
            repository.Save(newer);
            using (var connection = new SqliteConnection(
                       $"Data Source={databasePath};Pooling=False"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    UPDATE scan_sessions SET base_scan_id = NULL;
                    DELETE FROM scan_files WHERE is_deleted = 1;
                    """;
                command.ExecuteNonQuery();
            }

            using var child = repository.Begin(rootPath, DateTime.UnixEpoch);
            child.Append([CreateFile("child.txt", 30)],
                [new ScanError("private", "IOException", "Read failed.")]);
            child.Complete(DateTime.UnixEpoch.AddSeconds(9));
            using var next = repository.Begin(rootPath, DateTime.UnixEpoch);
            next.Append([], [new ScanError("private", "IOException", "Read failed.")]);
            next.Complete(DateTime.UnixEpoch.AddSeconds(8));

            Assert.Equal(["child.txt", "newer.txt"],
                repository.Get(next.ScanId)!.Files.Select(file => file.RelativePath));
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(databasePath)!, recursive: true);
        }
    }

    [Fact]
    public void OverlappingWriters_CompleteScanStillRemovesMissingSiblingFiles()
    {
        var databasePath = Path.Combine(CreateTemporaryDirectory(), "atlasum.db");

        try
        {
            var repository = new SqliteScanSessionRepository(databasePath);
            using var later = repository.Begin(Path.GetTempPath(), DateTime.UnixEpoch);
            using var sibling = repository.Begin(Path.GetTempPath(), DateTime.UnixEpoch);
            sibling.Append([CreateFile("sibling.txt", 20)], []);
            sibling.Complete(DateTime.UnixEpoch.AddSeconds(1));
            later.Append([CreateFile("later.txt", 30)], []);
            later.Complete(DateTime.UnixEpoch.AddSeconds(2));

            Assert.Equal("later.txt", Assert.Single(repository.Get(later.ScanId)!.Files).RelativePath);
            Assert.Equal("sibling.txt", Assert.Single(repository.Get(sibling.ScanId)!.Files).RelativePath);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(databasePath)!, recursive: true);
        }
    }

    [Fact]
    public void ListRecent_AggregatesEffectiveStatsAcrossLineagesAndEmptySessions()
    {
        var databasePath = Path.Combine(CreateTemporaryDirectory(), "atlasum.db");
        var rootPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));

        try
        {
            var repository = new SqliteScanSessionRepository(databasePath);
            var initial = ScanSession.Create(rootPath, DateTime.UnixEpoch,
                DateTime.UnixEpoch.AddSeconds(1),
                [CreateFile("keep.txt", 10), CreateFile("remove.txt", 20)], []);
            repository.Save(initial);
            var delta = ScanSession.Create(rootPath, DateTime.UnixEpoch,
                DateTime.UnixEpoch.AddSeconds(2),
                [CreateFile("keep.txt", 10), CreateFile("new.txt", 40)],
                [new ScanError("private", "IOException", "Read failed.")]);
            repository.Save(delta);
            var final = ScanSession.Create(rootPath, DateTime.UnixEpoch,
                DateTime.UnixEpoch.AddSeconds(3), [CreateFile("keep.txt", 15)], []);
            repository.Save(final);
            var empty = ScanSession.Create(rootPath + "-other", DateTime.UnixEpoch,
                DateTime.UnixEpoch.AddSeconds(4), [], []);
            repository.Save(empty);
            using var incomplete = repository.Begin(rootPath, DateTime.UnixEpoch);

            var summaries = repository.ListRecent(10);

            Assert.Equal([empty.Id, final.Id, delta.Id, initial.Id], summaries.Select(summary => summary.Id));
            Assert.Equal([0L, 1L, 3L, 2L], summaries.Select(summary => summary.FileCount));
            Assert.Equal([0L, 15L, 70L, 30L], summaries.Select(summary => summary.TotalSizeBytes));
            Assert.Equal([0L, 0L, 1L, 0L], summaries.Select(summary => summary.ErrorCount));
            Assert.Equal(summaries.Take(2), repository.ListRecent(2));
            foreach (var summary in summaries)
            {
                Assert.Equal(repository.GetSummary(summary.Id), summary);
            }
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(databasePath)!, recursive: true);
        }
    }

    [Fact]
    public void IncrementalWriter_PreservesDistinctCaseSensitivePaths()
    {
        var databasePath = Path.Combine(CreateTemporaryDirectory(), "atlasum.db");
        var rootPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));

        try
        {
            var repository = new SqliteScanSessionRepository(databasePath);
            var upper = CreateFile("Photo.jpg", 10);
            var lower = CreateFile("photo.jpg", 20);
            Guid scanId;

            using (var writer = repository.Begin(rootPath, DateTime.UnixEpoch))
            {
                scanId = writer.ScanId;
                writer.Append([upper, lower], []);
                writer.Complete(DateTime.UnixEpoch.AddSeconds(1));
            }

            var session = repository.Get(scanId);

            Assert.NotNull(session);
            Assert.Equal(
                ["Photo.jpg", "photo.jpg"],
                session.Files
                    .Select(file => file.RelativePath)
                    .OrderBy(path => path, StringComparer.Ordinal));
            Assert.Equal(2, repository.GetSummary(scanId)!.FileCount);
            Assert.Equal(2, repository.ListFiles(scanId, 0, 10).Files.Count);
            for (var repeat = 0; repeat < 3; repeat++)
            {
                Assert.Equal("Photo.jpg", Assert.Single(repository.ListFiles(scanId, 0, 1).Files).RelativePath);
                Assert.Equal("photo.jpg", Assert.Single(repository.ListFiles(scanId, 1, 1).Files).RelativePath);
            }
            Assert.Equal(
                "Photo.jpg",
                repository.GetFile(scanId, "Photo.jpg")!.RelativePath);
            Assert.Equal(
                "photo.jpg",
                repository.GetFile(scanId, "photo.jpg")!.RelativePath);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(databasePath)!, recursive: true);
        }
    }

    [Fact]
    public void IncrementalWriter_PreservesBaselineFilesWhenCurrentScanHasErrors()
    {
        var databasePath = Path.Combine(CreateTemporaryDirectory(), "atlasum.db");
        var rootPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));

        try
        {
            var repository = new SqliteScanSessionRepository(databasePath);
            var visible = CreateFile("visible.txt", 10);
            var uncertain = CreateFile("private/uncertain.txt", 20);
            Guid initialScanId;
            Guid incompleteDeltaScanId;

            using (var initialWriter = repository.Begin(rootPath, DateTime.UnixEpoch))
            {
                initialScanId = initialWriter.ScanId;
                initialWriter.Append([visible, uncertain], []);
                initialWriter.Complete(DateTime.UnixEpoch.AddSeconds(1));
            }

            using (var writer = repository.Begin(
                       rootPath,
                       DateTime.UnixEpoch.AddMinutes(1)))
            {
                incompleteDeltaScanId = writer.ScanId;
                writer.Append(
                    [visible],
                    [new ScanError(
                        "private",
                        "UnauthorizedAccessException",
                        "Access denied.")]);
                writer.Complete(DateTime.UnixEpoch.AddMinutes(2));
            }

            var effective = repository.Get(incompleteDeltaScanId);

            Assert.NotNull(effective);
            Assert.Equal(2, effective.Files.Count);
            Assert.Contains(
                effective.Files,
                file => file.RelativePath == "private/uncertain.txt");
            Assert.Single(effective.Errors);
            Assert.Equal(2, repository.Get(initialScanId)!.Files.Count);

            using var connection = new SqliteConnection(
                $"Data Source={databasePath};Mode=ReadOnly;Pooling=False");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT COUNT(*)
                FROM scan_files
                WHERE scan_id = $scanId AND is_deleted = 1;
                """;
            command.Parameters.AddWithValue(
                "$scanId",
                incompleteDeltaScanId.ToString("D"));

            Assert.Equal(0L, (long)command.ExecuteScalar()!);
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
    public void ListMediaFiles_FiltersPhotosAndVideosByExtensionAndPaginates()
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
                    CreateFile("photo.jpg", 10),
                    CreateFile("movie.MP4", 20),
                    CreateFile("notes.txt", 30),
                    CreateFile("photo2.webp", 40)
                ],
                []);
            repository.Save(session);

            var photos = repository.ListMediaFiles(
                session.Id,
                MediaKind.Photo,
                skip: 0,
                take: 1);
            var videos = repository.ListMediaFiles(
                session.Id,
                MediaKind.Video,
                skip: 0,
                take: 10);
            var all = repository.ListMediaFiles(
                session.Id,
                MediaKind.All,
                skip: 0,
                take: 10);

            Assert.Equal(2, photos.TotalCount);
            Assert.Single(photos.Files);
            Assert.Equal(1, videos.TotalCount);
            Assert.Equal("movie.MP4", Assert.Single(videos.Files).Name);
            Assert.Equal(3, all.TotalCount);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(databasePath)!, recursive: true);
        }
    }

    [Fact]
    public void ListMediaTimeline_GroupsMediaByModificationMonth()
    {
        var databasePath = Path.Combine(CreateTemporaryDirectory(), "atlasum.db");
        try
        {
            var repository = new SqliteScanSessionRepository(databasePath);
            var january = CreateFile("photo.jpg", 10) with
            {
                LastWriteTimeUtc = new DateTime(2026, 1, 12, 0, 0, 0, DateTimeKind.Utc)
            };
            var february = CreateFile("movie.mp4", 20) with
            {
                LastWriteTimeUtc = new DateTime(2026, 2, 12, 0, 0, 0, DateTimeKind.Utc)
            };
            var session = ScanSession.Create(
                Path.GetTempPath(),
                DateTime.UnixEpoch,
                DateTime.UnixEpoch.AddMinutes(1),
                [january, february],
                []);
            repository.Save(session);

            var timeline = repository.ListMediaTimeline(
                session.Id,
                MediaKind.All);

            Assert.Equal(
                ["2026-02", "2026-01"],
                timeline.Select(month => month.Month));
            Assert.Equal(20, timeline[0].TotalSizeBytes);
            Assert.Equal(10, timeline[1].TotalSizeBytes);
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

    private static FileRecord CreateFile(string relativePath, long sizeBytes)
    {
        return new FileRecord(
            relativePath,
            Path.GetFileName(relativePath),
            Path.GetExtension(relativePath),
            sizeBytes,
            DateTime.UnixEpoch,
            DateTime.UnixEpoch,
            DateTime.UnixEpoch,
            FileAttributes.Normal);
    }
}