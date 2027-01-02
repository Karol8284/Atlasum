using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using Atlasum.ConsoleApp;
using Atlasum.Core.Catalog;
using Atlasum.Core.Inventory;
using Atlasum.Core.Persistence;
using Atlasum.Core.ScanProfiles;
using Atlasum.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;

namespace Atlasum.IntegrationTests;

public sealed class SqliteDatabaseMaintenanceServiceTests
{
    [Fact]
    public void RepositoryInitialization_UsesPlatformPathComparison()
    {
        var databaseDirectory = CreateTemporaryDirectory();
        var databasePath = Path.Combine(databaseDirectory, "Atlasum.db");
        var alternatePath = Path.Combine(databaseDirectory, "atlasum.db");

        try
        {
            InitializeCompleteSchema(databasePath);
            var pathsIdentifyDistinctFiles = !File.Exists(alternatePath);
            InitializeCompleteSchema(alternatePath);

            var maintenance = new SqliteDatabaseMaintenanceService(databasePath);
            Assert.True(maintenance.Verify(databasePath).IsValid);
            Assert.True(maintenance.Verify(alternatePath).IsValid);
            Assert.Equal(
                pathsIdentifyDistinctFiles ? 2 : 1,
                Directory.EnumerateFiles(databaseDirectory, "*.db").Count());
        }
        finally
        {
            Directory.Delete(databaseDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task Restore_WaitsForInitializationBeforeRemovingCachedPath()
    {
        var databaseDirectory = CreateTemporaryDirectory();
        var databasePath = Path.Combine(databaseDirectory, "atlasum.db");

        try
        {
            InitializeCompleteSchema(databasePath);
            var initializer = typeof(SqliteCatalogRepository).Assembly.GetType(
                "Atlasum.Infrastructure.Persistence.SqliteDatabaseInitializer", throwOnError: true)!;
            var locks = Assert.IsType<ConcurrentDictionary<string, object>>(
                initializer.GetField("PathLocks", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null));
            var initialized = Assert.IsType<ConcurrentDictionary<string, byte>>(
                initializer.GetField("Initialized", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null));
            var restore = initializer.GetMethod("Restore", BindingFlags.Public | BindingFlags.Static)!;
            using var started = new ManualResetEventSlim();
            Task invalidation;
            bool completedWhileLocked;

            lock (locks[databasePath])
            {
                initialized.TryRemove(databasePath, out _);
                invalidation = Task.Factory.StartNew(
                    () =>
                    {
                        started.Set();
                        restore.Invoke(null, [databasePath, (Action)(() => { })]);
                    },
                    CancellationToken.None,
                    TaskCreationOptions.LongRunning,
                    TaskScheduler.Default);
                Assert.True(started.Wait(TimeSpan.FromSeconds(5)));
                completedWhileLocked = invalidation.Wait(TimeSpan.FromMilliseconds(500));
                initialized.TryAdd(databasePath, 0);
            }

            await invalidation.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(completedWhileLocked);
            Assert.False(initialized.ContainsKey(databasePath));
        }
        finally
        {
            Directory.Delete(databaseDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task Restore_AndCachedInitializationUseSamePathLock()
    {
        var databaseDirectory = CreateTemporaryDirectory();
        var databasePath = Path.Combine(databaseDirectory, "atlasum.db");
        var backupPath = Path.Combine(databaseDirectory, "backup.db");

        try
        {
            InitializeCompleteSchema(databasePath);
            var maintenance = new SqliteDatabaseMaintenanceService(databasePath);
            maintenance.Backup(backupPath);
            var initializer = typeof(SqliteCatalogRepository).Assembly.GetType(
                "Atlasum.Infrastructure.Persistence.SqliteDatabaseInitializer", throwOnError: true)!;
            var locks = Assert.IsType<ConcurrentDictionary<string, object>>(
                initializer.GetField("PathLocks", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null));
            using var restoreStarted = new ManualResetEventSlim();
            using var ensureStarted = new ManualResetEventSlim();
            Task restoration;
            Task initialization;
            bool restoreCompletedWhileLocked;
            bool ensureCompletedWhileLocked;

            lock (locks[databasePath])
            {
                restoration = Task.Factory.StartNew(
                    () =>
                    {
                        restoreStarted.Set();
                        maintenance.Restore(backupPath);
                    },
                    CancellationToken.None,
                    TaskCreationOptions.LongRunning,
                    TaskScheduler.Default);
                initialization = Task.Factory.StartNew(
                    () =>
                    {
                        ensureStarted.Set();
                        _ = new SqliteCatalogRepository(databasePath);
                    },
                    CancellationToken.None,
                    TaskCreationOptions.LongRunning,
                    TaskScheduler.Default);
                Assert.True(restoreStarted.Wait(TimeSpan.FromSeconds(5)));
                Assert.True(ensureStarted.Wait(TimeSpan.FromSeconds(5)));
                restoreCompletedWhileLocked = restoration.Wait(TimeSpan.FromMilliseconds(500));
                ensureCompletedWhileLocked = initialization.Wait(TimeSpan.FromMilliseconds(500));
            }

            await Task.WhenAll(restoration, initialization).WaitAsync(TimeSpan.FromSeconds(15));
            Assert.False(restoreCompletedWhileLocked);
            Assert.False(ensureCompletedWhileLocked);
            Assert.True(maintenance.Verify(databasePath).IsValid);
        }
        finally
        {
            Directory.Delete(databaseDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task CachedInitialization_WaitsUntilReplacementIsInvalidated()
    {
        var databaseDirectory = CreateTemporaryDirectory();
        var databasePath = Path.Combine(databaseDirectory, "atlasum.db");
        var backupPath = Path.Combine(databaseDirectory, "backup.db");

        try
        {
            InitializeCompleteSchema(databasePath);
            File.Copy(databasePath, backupPath);
            DowngradeToSchema1(backupPath);
            var initializer = typeof(SqliteCatalogRepository).Assembly.GetType(
                "Atlasum.Infrastructure.Persistence.SqliteDatabaseInitializer", throwOnError: true)!;
            var restore = initializer.GetMethod("Restore", BindingFlags.Public | BindingFlags.Static)!;
            using var replaced = new ManualResetEventSlim();
            using var releaseRestore = new ManualResetEventSlim();
            using var ensureStarted = new ManualResetEventSlim();
            var restoration = Task.Factory.StartNew(
                () => restore.Invoke(null, [databasePath, (Action)(() =>
                {
                    File.Copy(backupPath, databasePath, overwrite: true);
                    replaced.Set();
                    if (!releaseRestore.Wait(TimeSpan.FromSeconds(10)))
                    {
                        throw new TimeoutException();
                    }
                })]),
                CancellationToken.None,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default);

            Task initialization;
            bool completedBeforeRelease;
            try
            {
                Assert.True(replaced.Wait(TimeSpan.FromSeconds(5)));
                initialization = Task.Factory.StartNew(
                    () =>
                    {
                        ensureStarted.Set();
                        Assert.Empty(new SqliteStorageVolumeRepository(databasePath).List());
                    },
                    CancellationToken.None,
                    TaskCreationOptions.LongRunning,
                    TaskScheduler.Default);
                Assert.True(ensureStarted.Wait(TimeSpan.FromSeconds(5)));
                completedBeforeRelease = initialization.Wait(TimeSpan.FromMilliseconds(500));
            }
            finally
            {
                releaseRestore.Set();
            }

            await Task.WhenAll(restoration, initialization).WaitAsync(TimeSpan.FromSeconds(15));
            Assert.False(completedBeforeRelease);
            Assert.True(new SqliteDatabaseMaintenanceService(databasePath).Verify(databasePath).IsValid);
        }
        finally
        {
            Directory.Delete(databaseDirectory, recursive: true);
        }
    }

    [Fact]
    public void Restore_WhenReplacementThrows_InvalidatesCachedDatabase()
    {
        var databaseDirectory = CreateTemporaryDirectory();
        var databasePath = Path.Combine(databaseDirectory, "atlasum.db");
        var backupPath = Path.Combine(databaseDirectory, "backup.db");

        try
        {
            InitializeCompleteSchema(databasePath);
            File.Copy(databasePath, backupPath);
            DowngradeToSchema1(backupPath);
            var initializer = typeof(SqliteCatalogRepository).Assembly.GetType(
                "Atlasum.Infrastructure.Persistence.SqliteDatabaseInitializer", throwOnError: true)!;
            var restore = initializer.GetMethod("Restore", BindingFlags.Public | BindingFlags.Static)!;

            var exception = Assert.Throws<TargetInvocationException>(() =>
                restore.Invoke(null, [databasePath, (Action)(() =>
                {
                    File.Copy(backupPath, databasePath, overwrite: true);
                    throw new IOException("Replacement failed after changing the database.");
                })]));

            Assert.IsType<IOException>(exception.InnerException);
            Assert.Empty(new SqliteStorageVolumeRepository(databasePath).List());
            Assert.True(new SqliteDatabaseMaintenanceService(databasePath).Verify(databasePath).IsValid);
        }
        finally
        {
            Directory.Delete(databaseDirectory, recursive: true);
        }
    }

    [Fact]
    public void RepositoryInitialization_InitializesCaseDistinctDatabasePathsSeparatelyOnCaseSensitiveFileSystem()
    {
        var databaseDirectory = CreateTemporaryDirectory();
        var upperDatabasePath = Path.Combine(databaseDirectory, "Atlasum.db");
        var lowerDatabasePath = Path.Combine(databaseDirectory, "atlasum.db");
        var caseProbePath = Path.Combine(databaseDirectory, "CaseProbe");
        var lowerCaseProbePath = Path.Combine(databaseDirectory, "caseprobe");

        try
        {
            File.WriteAllText(caseProbePath, string.Empty);
            if (File.Exists(lowerCaseProbePath))
            {
                return;
            }

            _ = new SqliteCatalogRepository(upperDatabasePath);
            _ = new SqliteCatalogRepository(lowerDatabasePath);

            Assert.True(new SqliteDatabaseMaintenanceService(upperDatabasePath).Verify(upperDatabasePath).IsValid);
            Assert.True(new SqliteDatabaseMaintenanceService(lowerDatabasePath).Verify(lowerDatabasePath).IsValid);
        }
        finally
        {
            Directory.Delete(databaseDirectory, recursive: true);
        }
    }

    [Fact]
    public void BackupAndRestore_RestoreCatalogSnapshotWithoutOverwritingBackup()
    {
        var databaseDirectory = CreateTemporaryDirectory();
        var databasePath = Path.Combine(databaseDirectory, "atlasum.db");
        var backupPath = Path.Combine(databaseDirectory, "atlasum-backup.db");
        var itemPath = Path.Combine(databaseDirectory, "archive", "photo.jpg");

        try
        {
            var sessionRepository = new SqliteScanSessionRepository(databasePath);
            var catalogRepository = new SqliteCatalogRepository(databasePath);
            _ = new SqliteOperationPlanRepository(databasePath);
            var profileRepository = new SqliteScanProfileRepository(databasePath);
            var maintenance = new SqliteDatabaseMaintenanceService(databasePath);
            var session = ScanSession.Create(
                Path.GetDirectoryName(itemPath)!,
                DateTime.UtcNow.AddMinutes(-2),
                DateTime.UtcNow.AddMinutes(-1),
                [],
                []);
            var profile = new ScanProfile(
                Guid.NewGuid(),
                "Archive",
                Path.GetDirectoryName(itemPath)!,
                IncludeHiddenAndSystemFiles: false,
                FollowReparsePoints: false,
                MaximumDepth: null,
                ExcludedDirectoryPaths: [],
                UpdatedAtUtc: DateTime.UtcNow);

            sessionRepository.Save(session);
            catalogRepository.Save(new CatalogEntry(
                itemPath,
                "Photos/Trips",
                "Original note",
                [],
                [],
                DateTime.UtcNow));
            new CatalogViewService(catalogRepository).Save(
                "Trips",
                new CatalogSearchFilter(CategoryPath: "Photos"));
            profileRepository.Save(profile);

            Assert.Equal(backupPath, maintenance.Backup(backupPath));
            Assert.True(maintenance.Verify(backupPath).IsValid);
            Assert.Throws<IOException>(() => maintenance.Backup(backupPath));

            catalogRepository.Save(new CatalogEntry(
                itemPath,
                "Documents",
                "Changed after backup",
                [],
                [],
                DateTime.UtcNow));

            maintenance.Restore(backupPath);

            var restoredCatalog = new SqliteCatalogRepository(databasePath);
            var restoredSession = new SqliteScanSessionRepository(databasePath).Get(session.Id);
            var restoredEntry = restoredCatalog.Get(itemPath);
            Assert.NotNull(restoredSession);
            Assert.NotNull(restoredEntry);
            Assert.Equal("Photos/Trips", restoredEntry.CategoryPath);
            Assert.Equal("Original note", restoredEntry.Note);
            Assert.Single(new CatalogViewService(restoredCatalog).List());
            Assert.Equal("Archive", Assert.Single(new SqliteScanProfileRepository(databasePath).List()).Name);
            Assert.Empty(Directory.EnumerateFiles(databaseDirectory, "*.tmp"));
        }
        finally
        {
            Directory.Delete(databaseDirectory, recursive: true);
        }
    }

    [Fact]
    public void Restore_RejectsCorruptedBackupAndPreservesActiveDatabase()
    {
        var databaseDirectory = CreateTemporaryDirectory();
        var databasePath = Path.Combine(databaseDirectory, "atlasum.db");
        var invalidBackupPath = Path.Combine(databaseDirectory, "invalid.db");

        try
        {
            _ = new SqliteScanSessionRepository(databasePath);
            _ = new SqliteCatalogRepository(databasePath);
            _ = new SqliteOperationPlanRepository(databasePath);
            _ = new SqliteScanProfileRepository(databasePath);
            var maintenance = new SqliteDatabaseMaintenanceService(databasePath);
            File.WriteAllText(invalidBackupPath, "not a sqlite database");

            var verification = maintenance.Verify(invalidBackupPath);

            Assert.False(verification.IsValid);
            Assert.NotEmpty(verification.Errors);
            Assert.Throws<InvalidDataException>(() => maintenance.Restore(invalidBackupPath));
            Assert.True(maintenance.Verify(databasePath).IsValid);
        }
        finally
        {
            Directory.Delete(databaseDirectory, recursive: true);
        }
    }

    [Fact]
    public void Verify_RejectsSqliteDatabaseWithIncompleteAtlasumSchema()
    {
        var databaseDirectory = CreateTemporaryDirectory();
        var databasePath = Path.Combine(databaseDirectory, "foreign.db");

        try
        {
            var maintenance = new SqliteDatabaseMaintenanceService(databasePath);
            using (var connection = new SqliteConnection($"Data Source={databasePath};Pooling=False"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = "CREATE TABLE scan_sessions (id TEXT PRIMARY KEY);";
                command.ExecuteNonQuery();
            }

            var verification = maintenance.Verify(databasePath);

            Assert.False(verification.IsValid);
            Assert.Contains(
                verification.Errors,
                error => error.Contains("not an Atlasum database", StringComparison.Ordinal));
            Assert.Contains(
                verification.Errors,
                error => error.Contains("scan_sessions.root_path", StringComparison.Ordinal));
            Assert.Contains(
                verification.Errors,
                error => error.Contains("catalog_entries", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(databaseDirectory, recursive: true);
        }
    }

    [Fact]
    public void RepositoryInitialization_RejectsForeignDatabaseWithoutMutatingIt()
    {
        var databaseDirectory = CreateTemporaryDirectory();
        var databasePath = Path.Combine(databaseDirectory, "foreign.db");

        try
        {
            using (var connection = new SqliteConnection($"Data Source={databasePath};Pooling=False"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = "CREATE TABLE external_records (id TEXT PRIMARY KEY, value TEXT);";
                command.ExecuteNonQuery();
            }

            var exception = Assert.Throws<InvalidDataException>(
                () => new SqliteScanSessionRepository(databasePath));

            Assert.Contains("not an Atlasum database", exception.Message);
            using var verificationConnection = new SqliteConnection($"Data Source={databasePath};Mode=ReadOnly;Pooling=False");
            verificationConnection.Open();
            using var tableCommand = verificationConnection.CreateCommand();
            tableCommand.CommandText =
                "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'scan_sessions';";
            Assert.Equal(0L, tableCommand.ExecuteScalar());
        }
        finally
        {
            Directory.Delete(databaseDirectory, recursive: true);
        }
    }

    [Fact]
    public void FreshDatabase_VolumeRepositoryCanInitializeBeforeOtherRepositories()
    {
        var databaseDirectory = CreateTemporaryDirectory();
        var databasePath = Path.Combine(databaseDirectory, "atlasum.db");

        try
        {
            var volumes = new SqliteStorageVolumeRepository(databasePath);
            var volumeId = volumes.Register(
                new Atlasum.Core.Storage.StorageVolumeIdentity("test-volume", "serial", 100, "Archive"),
                DateTime.UnixEpoch);
            InitializeCompleteSchema(databasePath);

            Assert.Equal(volumeId, volumes.GetByIdentity("test-volume")!.Id);
            Assert.True(new SqliteDatabaseMaintenanceService(databasePath).Verify(databasePath).IsValid);
            _ = new SqliteScanSessionRepository(databasePath);
        }
        finally
        {
            Directory.Delete(databaseDirectory, recursive: true);
        }
    }

    [Fact]
    public void LegacyMigration_AcceptsCompletionColumnWithoutVolumeColumn()
    {
        var databaseDirectory = CreateTemporaryDirectory();
        var databasePath = Path.Combine(databaseDirectory, "atlasum.db");
        var seedPath = Path.Combine(databaseDirectory, "seed.db");

        try
        {
            InitializeCompleteSchema(seedPath);
            File.Copy(seedPath, databasePath);
            using (var connection = new SqliteConnection($"Data Source={databasePath};Pooling=False"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    PRAGMA application_id = 0;
                    PRAGMA user_version = 0;
                    ALTER TABLE scan_sessions DROP COLUMN storage_volume_id;
                    DROP TABLE storage_volumes;
                    DROP TABLE schema_migrations;
                    """;
                command.ExecuteNonQuery();
            }

            _ = new SqliteStorageVolumeRepository(databasePath);
            var verification =
                new SqliteDatabaseMaintenanceService(databasePath)
                    .Verify(databasePath);
            Assert.True(
                verification.IsValid,
                string.Join("; ", verification.Errors));
        }
        finally
        {
            Directory.Delete(databaseDirectory, recursive: true);
        }
    }

    [Fact]
    public void LegacyMigration_DoesNotDependOnRepositoryInitializationOrder()
    {
        var databaseDirectory = CreateTemporaryDirectory();
        var databasePath = Path.Combine(databaseDirectory, "atlasum.db");
        var seedPath = Path.Combine(databaseDirectory, "seed.db");

        try
        {
            InitializeCompleteSchema(seedPath);
            File.Copy(seedPath, databasePath);
            using (var connection = new SqliteConnection($"Data Source={databasePath};Pooling=False"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    PRAGMA application_id = 0;
                    PRAGMA user_version = 0;
                    DROP INDEX ix_scan_sessions_base;
                    ALTER TABLE scan_files DROP COLUMN is_deleted;
                    ALTER TABLE scan_sessions DROP COLUMN base_scan_id;
                    ALTER TABLE scan_sessions DROP COLUMN is_completed;
                    ALTER TABLE scan_sessions DROP COLUMN storage_volume_id;
                    DROP TABLE storage_volumes;
                    DROP TABLE schema_migrations;
                    """;
                command.ExecuteNonQuery();
            }

            _ = new SqliteScanProfileRepository(databasePath);
            _ = new SqliteCatalogRepository(databasePath);

            var maintenance = new SqliteDatabaseMaintenanceService(databasePath);
            Assert.True(maintenance.Verify(databasePath).IsValid);
        }
        finally
        {
            Directory.Delete(databaseDirectory, recursive: true);
        }
    }

    [Fact]
    public void Schema1Migration_CreatesBackupAndPreservesCatalogData()
    {
        var databaseDirectory = CreateTemporaryDirectory();
        var databasePath = Path.Combine(databaseDirectory, "atlasum.db");
        var seedPath = Path.Combine(databaseDirectory, "seed.db");
        var itemPath = Path.Combine(databaseDirectory, "archive", "photo.jpg");

        try
        {
            InitializeCompleteSchema(seedPath);
            var originalCatalog = new SqliteCatalogRepository(seedPath);
            originalCatalog.Save(new CatalogEntry(
                itemPath,
                "Photos/Trips",
                "Preserved across schema migration",
                ["favorite"],
                [],
                DateTime.Parse("2026-01-01T00:00:00Z",
                    null,
                    System.Globalization.DateTimeStyles.RoundtripKind)));

            File.Copy(seedPath, databasePath);
            DowngradeToSchema1(databasePath);

            var migratedCatalog = new SqliteCatalogRepository(databasePath);
            var migrated = migratedCatalog.Get(itemPath);

            Assert.NotNull(migrated);
            Assert.Equal("Photos/Trips", migrated.CategoryPath);
            Assert.Equal("Preserved across schema migration", migrated.Note);
            Assert.Contains("favorite", migrated.Tags);
            Assert.True(
                new SqliteDatabaseMaintenanceService(databasePath)
                    .Verify(databasePath)
                    .IsValid);

            var backupPath = Assert.Single(
                Directory.EnumerateFiles(
                    databaseDirectory,
                    "atlasum.db.before-schema-1-*.db"));
            using (var backupConnection = new SqliteConnection(
                       $"Data Source={backupPath};Mode=ReadOnly;Pooling=False"))
            {
                backupConnection.Open();
                using var versionCommand = backupConnection.CreateCommand();
                versionCommand.CommandText = "PRAGMA user_version;";
                Assert.Equal(1L, (long)versionCommand.ExecuteScalar()!);
                versionCommand.CommandText =
                    "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'storage_volumes';";
                Assert.Equal(0L, (long)versionCommand.ExecuteScalar()!);
            }
            Assert.True(
                new SqliteDatabaseMaintenanceService(databasePath)
                    .Verify(backupPath)
                    .IsValid);
            Assert.Empty(Directory.EnumerateFiles(databaseDirectory, "*.tmp"));

            using (var connection = new SqliteConnection(
                       $"Data Source={databasePath};Mode=ReadOnly;Pooling=False"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    SELECT from_version, to_version, backup_path
                    FROM schema_migrations
                    WHERE id = 2;
                    """;
                using var reader = command.ExecuteReader();
                Assert.True(reader.Read());
                Assert.Equal(1, reader.GetInt32(0));
                Assert.Equal(2, reader.GetInt32(1));
                Assert.Equal(backupPath, reader.GetString(2));
                reader.Close();

                command.CommandText =
                    "SELECT COUNT(*) FROM storage_volumes;";
                Assert.Equal(0L, (long)command.ExecuteScalar()!);
                command.CommandText =
                    "SELECT COUNT(*) FROM pragma_table_info('scan_sessions') WHERE name = 'storage_volume_id';";
                Assert.Equal(1L, (long)command.ExecuteScalar()!);
            }

            new SqliteDatabaseMaintenanceService(databasePath).Restore(backupPath);
            var restoredAfterRollback = new SqliteCatalogRepository(databasePath).Get(itemPath);
            Assert.NotNull(restoredAfterRollback);
            Assert.Equal(
                "Preserved across schema migration",
                restoredAfterRollback.Note);
            Assert.Empty(new SqliteStorageVolumeRepository(databasePath).List());
        }
        finally
        {
            Directory.Delete(databaseDirectory, recursive: true);
        }
    }

    [Fact]
    public void Schema2Migration_CreatesBackupAndAddsDeltaColumns()
    {
        var databaseDirectory = CreateTemporaryDirectory();
        var databasePath = Path.Combine(databaseDirectory, "atlasum.db");
        var seedPath = Path.Combine(databaseDirectory, "seed.db");

        try
        {
            InitializeCompleteSchema(seedPath);
            File.Copy(seedPath, databasePath);
            using (var connection = new SqliteConnection(
                       $"Data Source={databasePath};Pooling=False"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    DROP INDEX ix_scan_sessions_base;
                    ALTER TABLE scan_files DROP COLUMN is_deleted;
                    ALTER TABLE scan_sessions DROP COLUMN base_scan_id;
                    DELETE FROM schema_migrations WHERE id = 3;
                    PRAGMA user_version = 2;
                    """;
                command.ExecuteNonQuery();
            }

            _ = new SqliteScanSessionRepository(databasePath);

            Assert.True(
                new SqliteDatabaseMaintenanceService(databasePath)
                    .Verify(databasePath)
                    .IsValid);
            var backupPath = Assert.Single(
                Directory.EnumerateFiles(
                    databaseDirectory,
                    "atlasum.db.before-schema-2-*.db"));

            using var verificationConnection = new SqliteConnection(
                $"Data Source={databasePath};Mode=ReadOnly;Pooling=False");
            verificationConnection.Open();
            using var verificationCommand = verificationConnection.CreateCommand();
            verificationCommand.CommandText =
                "SELECT COUNT(*) FROM pragma_table_info('scan_sessions') WHERE name = 'base_scan_id';";
            Assert.Equal(1L, (long)verificationCommand.ExecuteScalar()!);
            verificationCommand.CommandText =
                "SELECT COUNT(*) FROM pragma_table_info('scan_files') WHERE name = 'is_deleted';";
            Assert.Equal(1L, (long)verificationCommand.ExecuteScalar()!);
            verificationCommand.CommandText =
                "SELECT from_version, to_version, backup_path FROM schema_migrations WHERE id = 3;";
            using var reader = verificationCommand.ExecuteReader();
            Assert.True(reader.Read());
            Assert.Equal(2, reader.GetInt32(0));
            Assert.Equal(3, reader.GetInt32(1));
            Assert.Equal(backupPath, reader.GetString(2));
        }
        finally
        {
            Directory.Delete(databaseDirectory, recursive: true);
        }
    }

    [Theory]
    [InlineData("DELETE")]
    [InlineData("WAL")]
    public async Task Schema1Migration_WaitsForExistingWriterBeforeCreatingBackup(string journalMode)
    {
        var databaseDirectory = CreateTemporaryDirectory();
        var databasePath = Path.Combine(databaseDirectory, "atlasum.db");
        var seedPath = Path.Combine(databaseDirectory, "seed.db");
        var itemPath = Path.Combine(databaseDirectory, "photo.jpg");

        try
        {
            InitializeCompleteSchema(seedPath);
            var catalog = new SqliteCatalogRepository(seedPath);
            catalog.Save(new CatalogEntry(itemPath, "Photos", "Before", [], [], DateTime.UtcNow));
            File.Copy(seedPath, databasePath);
            DowngradeToSchema1(databasePath);
            using (var setup = new SqliteConnection($"Data Source={databasePath};Pooling=False"))
            {
                setup.Open();
                using var command = setup.CreateCommand();
                command.CommandText = $"""
                    PRAGMA journal_mode = {journalMode};
                    """;
                command.ExecuteNonQuery();
            }

            using var writer = new SqliteConnection($"Data Source={databasePath};Pooling=False");
            writer.Open();
            using var transaction = writer.BeginTransaction();
            using (var command = writer.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = "UPDATE catalog_entries SET note = 'Committed before migration' WHERE item_path = $path;";
                command.Parameters.AddWithValue("$path", itemPath);
                command.ExecuteNonQuery();
            }

            File.Delete(databasePath + ".schema-migration.lock");
            var migration = Task.Run(() => new SqliteScanSessionRepository(databasePath));
            var migrationStarted = SpinWait.SpinUntil(
                () => File.Exists(databasePath + ".schema-migration.lock"),
                TimeSpan.FromSeconds(5));
            await Task.Delay(750);
            var backupBeforeCommit = Directory.EnumerateFiles(
                databaseDirectory, "atlasum.db.before-schema-1-*.db").Any();
            transaction.Commit();
            await migration;

            Assert.True(migrationStarted);
            Assert.False(backupBeforeCommit);
            var backupPath = Assert.Single(Directory.EnumerateFiles(
                databaseDirectory, "atlasum.db.before-schema-1-*.db"));
            using var backup = new SqliteConnection($"Data Source={backupPath};Mode=ReadOnly;Pooling=False");
            backup.Open();
            using var query = backup.CreateCommand();
            query.CommandText = "SELECT note FROM catalog_entries WHERE item_path = $path;";
            query.Parameters.AddWithValue("$path", itemPath);
            Assert.Equal("Committed before migration", query.ExecuteScalar());
            Assert.Empty(Directory.EnumerateFiles(databaseDirectory, "*.tmp"));
        }
        finally
        {
            Directory.Delete(databaseDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task NewDatabaseInitialization_IsSerializedAcrossProcesses()
    {
        var databaseDirectory = CreateTemporaryDirectory();
        var databasePath = Path.Combine(databaseDirectory, "atlasum.db");
        var consoleAssembly = typeof(ConsoleApplication).Assembly.Location;
        using var first = new Process();
        using var second = new Process();
        var started = new List<Process>();

        try
        {
            foreach (var process in new[] { first, second })
            {
                process.StartInfo = new ProcessStartInfo("dotnet")
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                process.StartInfo.ArgumentList.Add(consoleAssembly);
                process.StartInfo.ArgumentList.Add("--database");
                process.StartInfo.ArgumentList.Add(databasePath);
                process.StartInfo.ArgumentList.Add("profile");
                process.StartInfo.ArgumentList.Add("list");
            }

            bool databaseCreatedWhileLocked;
            bool firstExitedWhileLocked;
            bool secondExitedWhileLocked;
            using (new FileStream(
                       databasePath + ".schema-migration.lock",
                       FileMode.OpenOrCreate,
                       FileAccess.ReadWrite,
                       FileShare.None))
            {
                Assert.True(first.Start());
                started.Add(first);
                Assert.True(second.Start());
                started.Add(second);
                await Task.Delay(1000);
                databaseCreatedWhileLocked = File.Exists(databasePath);
                firstExitedWhileLocked = first.HasExited;
                secondExitedWhileLocked = second.HasExited;
            }

            await Task.WhenAll(first.WaitForExitAsync(), second.WaitForExitAsync())
                .WaitAsync(TimeSpan.FromSeconds(15));
            var firstError = await first.StandardError.ReadToEndAsync();
            var secondError = await second.StandardError.ReadToEndAsync();

            Assert.False(databaseCreatedWhileLocked);
            Assert.False(firstExitedWhileLocked);
            Assert.False(secondExitedWhileLocked);
            Assert.True(first.ExitCode == 0, firstError);
            Assert.True(second.ExitCode == 0, secondError);
            Assert.True(new SqliteDatabaseMaintenanceService(databasePath).Verify(databasePath).IsValid);
            Assert.Empty(Directory.EnumerateFiles(databaseDirectory, "*.before-schema-*.db"));
        }
        finally
        {
            foreach (var process in started)
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync();
                }
            }

            Directory.Delete(databaseDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task Schema1Migration_IsSerializedAcrossRepositoryHosts()
    {
        var databaseDirectory = CreateTemporaryDirectory();
        var databasePath = Path.Combine(databaseDirectory, "atlasum.db");
        var seedPath = Path.Combine(databaseDirectory, "seed.db");

        try
        {
            InitializeCompleteSchema(seedPath);
            File.Copy(seedPath, databasePath);
            DowngradeToSchema1(databasePath);

            await Task.WhenAll(
                Task.Run(() => new SqliteCatalogRepository(databasePath)),
                Task.Run(() => new SqliteScanSessionRepository(databasePath)),
                Task.Run(() => new SqliteOperationPlanRepository(databasePath)),
                Task.Run(() => new SqliteScanProfileRepository(databasePath)));

            Assert.Single(
                Directory.EnumerateFiles(
                    databaseDirectory,
                    "atlasum.db.before-schema-1-*.db"));
            Assert.True(
                new SqliteDatabaseMaintenanceService(databasePath)
                    .Verify(databasePath)
                    .IsValid);
        }
        finally
        {
            Directory.Delete(databaseDirectory, recursive: true);
        }
    }

    [Fact]
    public void Open_ShouldSkipContentCheck_WhileVerifyStillReportsOrphanedRows()
    {
        var databaseDirectory = CreateTemporaryDirectory();
        var databasePath = Path.Combine(databaseDirectory, "atlasum.db");

        try
        {
            InitializeCompleteSchema(databasePath);
            using (var connection = new SqliteConnection($"Data Source={databasePath};Pooling=False"))
            {
                connection.Open();
                using (var disableForeignKeys = connection.CreateCommand())
                {
                    disableForeignKeys.CommandText = "PRAGMA foreign_keys = OFF;";
                    disableForeignKeys.ExecuteNonQuery();
                }

                using var insertOrphan = connection.CreateCommand();
                insertOrphan.CommandText = """
                    INSERT INTO scan_files (
                        scan_id,
                        relative_path,
                        name,
                        extension,
                        size_bytes,
                        created_time_utc,
                        last_write_time_utc,
                        last_access_time_utc,
                        attributes)
                    VALUES (
                        'missing-session',
                        'orphan.txt',
                        'orphan.txt',
                        '.txt',
                        1,
                        '2026-01-01T00:00:00Z',
                        '2026-01-01T00:00:00Z',
                        '2026-01-01T00:00:00Z',
                        0);
                    """;
                insertOrphan.ExecuteNonQuery();
            }

            _ = new SqliteScanSessionRepository(databasePath);

            var verification = new SqliteDatabaseMaintenanceService(databasePath).Verify(databasePath);

            Assert.False(verification.IsValid);
            Assert.Contains(
                verification.Errors,
                error => error.Contains(
                    "Foreign-key violation in table scan_files",
                    StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(databaseDirectory, recursive: true);
        }
    }

    [Fact]
    public void Restore_OverwritesCorruptedActiveDatabaseFromVerifiedBackup()
    {
        var databaseDirectory = CreateTemporaryDirectory();
        var databasePath = Path.Combine(databaseDirectory, "atlasum.db");
        var backupPath = Path.Combine(databaseDirectory, "atlasum-backup.db");

        try
        {
            InitializeCompleteSchema(databasePath);
            var maintenance = new SqliteDatabaseMaintenanceService(databasePath);
            maintenance.Backup(backupPath);
            File.WriteAllText(databasePath, "corrupted active database");

            maintenance.Restore(backupPath);

            Assert.True(maintenance.Verify(databasePath).IsValid);
        }
        finally
        {
            Directory.Delete(databaseDirectory, recursive: true);
        }
    }

    [Fact]
    public void Restore_RefusesDamagedDatabaseWhileSidecarExists()
    {
        var databaseDirectory = CreateTemporaryDirectory();
        var databasePath = Path.Combine(databaseDirectory, "atlasum.db");
        var backupPath = Path.Combine(databaseDirectory, "atlasum-backup.db");
        var sidecarPath = databasePath + "-wal";

        try
        {
            InitializeCompleteSchema(databasePath);
            var maintenance = new SqliteDatabaseMaintenanceService(databasePath);
            maintenance.Backup(backupPath);
            File.WriteAllText(databasePath, "corrupted active database");
            File.WriteAllText(sidecarPath, "active sqlite sidecar");

            var exception = Assert.Throws<IOException>(() => maintenance.Restore(backupPath));

            Assert.Contains("Close all Atlasum hosts", exception.Message);
            Assert.Equal("corrupted active database", File.ReadAllText(databasePath));
            Assert.True(File.Exists(sidecarPath));
        }
        finally
        {
            Directory.Delete(databaseDirectory, recursive: true);
        }
    }

    [Fact]
    public void Restore_RefusesValidActiveDatabaseWhileSidecarExists()
    {
        var databaseDirectory = CreateTemporaryDirectory();
        var databasePath = Path.Combine(databaseDirectory, "atlasum.db");
        var backupPath = Path.Combine(databaseDirectory, "atlasum-backup.db");
        var sidecarPath = databasePath + "-wal";

        try
        {
            InitializeCompleteSchema(databasePath);
            var maintenance = new SqliteDatabaseMaintenanceService(databasePath);
            maintenance.Backup(backupPath);
            File.WriteAllText(sidecarPath, "active sqlite sidecar");

            var exception = Assert.Throws<IOException>(() => maintenance.Restore(backupPath));

            Assert.Contains("Close all Atlasum hosts", exception.Message);
            Assert.True(maintenance.Verify(databasePath).IsValid);
            Assert.True(File.Exists(sidecarPath));
        }
        finally
        {
            Directory.Delete(databaseDirectory, recursive: true);
        }
    }

    [Fact]
    public void ConsoleRestore_RequiresConfirmation()
    {
        var databaseDirectory = CreateTemporaryDirectory();
        var databasePath = Path.Combine(databaseDirectory, "atlasum.db");
        var backupPath = Path.Combine(databaseDirectory, "atlasum-backup.db");
        var itemPath = Path.Combine(databaseDirectory, "archive", "photo.jpg");

        try
        {
            InitializeCompleteSchema(databasePath);
            var catalogRepository = new SqliteCatalogRepository(databasePath);
            var catalog = new PersonalCatalogService(catalogRepository);
            catalog.SetCategory(itemPath, "Original");
            var maintenance = new SqliteDatabaseMaintenanceService(databasePath);
            maintenance.Backup(backupPath);
            catalog.SetCategory(itemPath, "Changed");
            using var output = new StringWriter();
            using var error = new StringWriter();

            Assert.Equal(
                2,
                ConsoleDatabaseMaintenance.Run(
                    ["database", "restore", backupPath],
                    maintenance,
                    output,
                    error));
            Assert.Contains("--confirm", error.ToString());
            Assert.Equal("Changed", catalogRepository.Get(itemPath)?.CategoryPath);

            error.GetStringBuilder().Clear();
            Assert.Equal(
                0,
                ConsoleDatabaseMaintenance.Run(
                    ["database", "restore", backupPath, "--confirm"],
                    maintenance,
                    output,
                    error));

            Assert.Equal("Original", new SqliteCatalogRepository(databasePath).Get(itemPath)?.CategoryPath);
            Assert.Contains("Restart all Atlasum hosts", output.ToString());
            Assert.Empty(error.ToString());
        }
        finally
        {
            Directory.Delete(databaseDirectory, recursive: true);
        }
    }

    private static void InitializeCompleteSchema(string databasePath)
    {
        _ = new SqliteScanSessionRepository(databasePath);
        _ = new SqliteCatalogRepository(databasePath);
        _ = new SqliteOperationPlanRepository(databasePath);
        _ = new SqliteScanProfileRepository(databasePath);
    }

    private static void DowngradeToSchema1(string databasePath)
    {
        using var connection = new SqliteConnection(
            $"Data Source={databasePath};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            DROP TABLE schema_migrations;
            DROP TABLE storage_volumes;
            DROP INDEX ix_scan_sessions_base;
            ALTER TABLE scan_files DROP COLUMN is_deleted;
            ALTER TABLE scan_sessions DROP COLUMN base_scan_id;
            ALTER TABLE scan_sessions DROP COLUMN storage_volume_id;
            PRAGMA user_version = 1;
            """;
        command.ExecuteNonQuery();
    }

    private static string CreateTemporaryDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "Atlasum.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
