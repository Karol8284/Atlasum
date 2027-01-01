using Microsoft.Data.Sqlite;

namespace Atlasum.Infrastructure.Persistence;

internal static class SqliteSchemaMetadata
{
    public const int ApplicationId = 0x41544C53;
    public const int LegacySchemaVersion = 1;
    public const int PreviousSchemaVersion = 2;
    public const int SchemaVersion = 3;

    public static readonly IReadOnlyDictionary<string, string[]> RequiredTableColumns =
        new Dictionary<string, string[]>
        {
            ["scan_sessions"] =
            [
                "id", "root_path", "started_at_utc", "completed_at_utc", "is_completed",
                "storage_volume_id", "base_scan_id"
            ],
            ["scan_files"] =
            [
                "scan_id", "relative_path", "name", "extension", "size_bytes",
                "created_time_utc", "last_write_time_utc", "last_access_time_utc", "attributes",
                "is_deleted"
            ],
            ["scan_errors"] = ["id", "scan_id", "path", "error_type", "message"],
            ["catalog_entries"] = ["item_path", "category_path", "note", "updated_at_utc"],
            ["catalog_tags"] = ["item_path", "tag"],
            ["catalog_relations"] = ["source_item_path", "target_item_path", "relation_type"],
            ["catalog_saved_views"] =
            [
                "id", "name", "text_query", "category_path", "tag", "relation_type", "updated_at_utc"
            ],
            ["operation_plans"] =
            [
                "id", "operation_type", "scope_root_path", "source_path", "destination_path",
                "expected_source_exists", "expected_source_is_directory", "expected_source_size_bytes",
                "expected_source_last_write_time_utc", "expected_source_attributes", "reason",
                "created_at_utc", "status"
            ],
            ["operation_journal"] = ["id", "plan_id", "occurred_at_utc", "event_type", "message"],
            ["scan_profiles"] =
            [
                "id", "name", "root_path", "include_hidden_and_system_files", "follow_reparse_points",
                "maximum_depth", "excluded_directory_paths_json", "updated_at_utc"
            ],
            ["schema_migrations"] =
            [
                "id", "from_version", "to_version", "applied_at_utc", "backup_path"
            ],
            ["storage_volumes"] =
            [
                "id", "volume_identity", "serial_number", "total_bytes", "display_name",
                "first_seen_at_utc", "last_seen_at_utc"
            ]
        };

    private static readonly HashSet<string> KnownTableNames =
    [
        "scan_sessions",
        "scan_files",
        "scan_errors",
        "catalog_entries",
        "catalog_tags",
        "catalog_relations",
        "catalog_saved_views",
        "operation_plans",
        "operation_journal",
        "scan_profiles",
        "schema_migrations",
        "storage_volumes"
    ];

    public static void ValidateExistingDatabase(string databasePath)
    {
        if (!File.Exists(databasePath))
        {
            return;
        }

        using var connection = OpenReadOnly(databasePath);
        var applicationId = ReadPragmaInteger(connection, "application_id");
        var schemaVersion = ReadPragmaInteger(connection, "user_version");

        if (applicationId == ApplicationId && schemaVersion == SchemaVersion)
        {
            var errors = SqliteDatabaseMaintenanceService.VerifySchema(
                connection,
                requireIdentity: true,
                requireComplete: true,
                checkContent: false);
            if (errors.Count > 0)
            {
                throw new InvalidDataException(
                    $"The existing Atlasum database is incompatible: {string.Join("; ", errors)}");
            }

            return;
        }

        if (applicationId == ApplicationId &&
            schemaVersion == PreviousSchemaVersion)
        {
            MigrateVersion2ToVersion3(databasePath);
            return;
        }

        if (applicationId == ApplicationId &&
            schemaVersion == LegacySchemaVersion)
        {
            MigrateVersion1ToVersion2(databasePath);
            MigrateVersion2ToVersion3(databasePath);
            return;
        }

        if (applicationId == 0 && schemaVersion == 0 && IsRecognizedLegacySchema(connection))
        {
            MigrateLegacySchema(databasePath);
            return;
        }

        throw new InvalidDataException(
            applicationId != ApplicationId
                ? $"The existing database is not an Atlasum database: {databasePath}"
                : $"The existing Atlasum database schema version {schemaVersion} is not supported.");
    }

    public static void StampWhenComplete(SqliteConnection connection, SqliteTransaction transaction)
    {
        EnsureSchemaMigrationsTable(connection, transaction);
        EnsureStorageVolumeSchema(connection, transaction);
        EnsureIncrementalScanSchema(connection, transaction);
        if (!HasCompleteKnownTableSet(connection))
        {
            return;
        }

        var errors = SqliteDatabaseMaintenanceService.VerifySchema(
            connection,
            requireIdentity: false,
            requireComplete: true,
            checkContent: false);
        if (errors.Count > 0)
        {
            throw new InvalidDataException(
                $"The Atlasum schema could not be marked as version {SchemaVersion}: {string.Join("; ", errors)}");
        }

        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            PRAGMA application_id = {ApplicationId};
            PRAGMA user_version = {SchemaVersion};
            """;
        command.ExecuteNonQuery();

        command.CommandText = """
            INSERT OR IGNORE INTO schema_migrations (
                id, from_version, to_version, applied_at_utc, backup_path)
            VALUES (0, 0, $toVersion, $appliedAtUtc, NULL);
            """;
        command.Parameters.AddWithValue("$toVersion", SchemaVersion);
        command.Parameters.AddWithValue(
            "$appliedAtUtc",
            DateTimeOffset.UtcNow.ToString("O"));
        command.ExecuteNonQuery();
    }

    private static bool HasCompleteKnownTableSet(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%';";

        using var reader = command.ExecuteReader();
        var tableNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (reader.Read())
        {
            tableNames.Add(reader.GetString(0));
        }

        return tableNames.SetEquals(KnownTableNames);
    }

    private static void MigrateLegacySchema(string databasePath)
    {
        using var migrationLock = AcquireMigrationLock(databasePath);
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false
        }.ToString());
        connection.Open();

        if (ReadPragmaInteger(connection, "application_id") == ApplicationId &&
            ReadPragmaInteger(connection, "user_version") == SchemaVersion)
        {
            return;
        }

        var needsCompletionColumn = !ReadColumnNames(connection, "scan_sessions").Contains("is_completed");
        var errors = SqliteDatabaseMaintenanceService.VerifySchema(
            connection,
            requireIdentity: false,
            requireComplete: false,
            expectedSchemaVersion: LegacySchemaVersion);
        if (needsCompletionColumn)
        {
            errors.RemoveAll(error =>
                error == "The required Atlasum column is missing: scan_sessions.is_completed"
                || error == "The Atlasum column definition is incompatible: scan_sessions.is_completed");
        }

        if (errors.Count == 0 && needsCompletionColumn)
        {
            using var transaction = connection.BeginTransaction();
            using var alterCommand = connection.CreateCommand();
            alterCommand.Transaction = transaction;
            alterCommand.CommandText =
                "ALTER TABLE scan_sessions ADD COLUMN is_completed INTEGER NOT NULL DEFAULT 1;";
            alterCommand.ExecuteNonQuery();
            transaction.Commit();
        }

        if (errors.Count > 0)
        {
            throw new InvalidDataException(
                $"The legacy Atlasum database is incompatible: {string.Join("; ", errors)}");
        }
    }

    private static void MigrateVersion1ToVersion2(string databasePath)
    {
        using var migrationLock = AcquireMigrationLock(databasePath);
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false
        }.ToString());
        connection.Open();
        using var transaction = connection.BeginTransaction();
        var currentVersion = ReadPragmaInteger(
            connection,
            "user_version");
        if (currentVersion >= PreviousSchemaVersion)
        {
            return;
        }
        if (currentVersion != LegacySchemaVersion)
        {
            throw new InvalidDataException(
                $"The Atlasum database changed schema version during migration: {currentVersion}.");
        }

        var verificationErrors =
            SqliteDatabaseMaintenanceService.VerifySchema(
                connection,
                requireIdentity: true,
                requireComplete: true,
                checkContent: true,
                expectedSchemaVersion: LegacySchemaVersion);
        if (verificationErrors.Count > 0)
        {
            throw new InvalidDataException(
                $"The schema 1 Atlasum database is incompatible: {string.Join("; ", verificationErrors)}");
        }

        var backupPath = SqliteDatabaseMaintenanceService.CreateMigrationBackup(
            databasePath,
            LegacySchemaVersion);

        try
        {
            EnsureSchemaMigrationsTable(connection, transaction);
            EnsureStorageVolumeSchema(connection, transaction);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO schema_migrations (
                    id, from_version, to_version, applied_at_utc, backup_path)
                VALUES (2, $fromVersion, $toVersion, $appliedAtUtc, $backupPath);

                PRAGMA user_version = 2;
                """;
            command.Parameters.AddWithValue("$fromVersion", LegacySchemaVersion);
            command.Parameters.AddWithValue("$toVersion", PreviousSchemaVersion);
            command.Parameters.AddWithValue(
                "$appliedAtUtc",
                DateTimeOffset.UtcNow.ToString("O"));
            command.Parameters.AddWithValue("$backupPath", backupPath);
            command.ExecuteNonQuery();

            var migratedErrors =
                SqliteDatabaseMaintenanceService.VerifySchema(
                    connection,
                    requireIdentity: true,
                    requireComplete: true,
                    checkContent: true,
                    expectedSchemaVersion: PreviousSchemaVersion);
            if (migratedErrors.Count > 0)
            {
                throw new InvalidDataException(
                    $"The schema 2 migration is invalid: {string.Join("; ", migratedErrors)}");
            }

            transaction.Commit();
        }
        catch
        {
            transaction.Rollback();
            throw;
        }
    }

    private static void MigrateVersion2ToVersion3(string databasePath)
    {
        using var migrationLock = AcquireMigrationLock(databasePath);
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false
        }.ToString());
        connection.Open();
        using var transaction = connection.BeginTransaction();
        var currentVersion = ReadPragmaInteger(connection, "user_version");
        if (currentVersion == SchemaVersion)
        {
            return;
        }
        if (currentVersion != PreviousSchemaVersion)
        {
            throw new InvalidDataException(
                $"The Atlasum database changed schema version during migration: {currentVersion}.");
        }

        var verificationErrors =
            SqliteDatabaseMaintenanceService.VerifySchema(
                connection,
                requireIdentity: true,
                requireComplete: true,
                checkContent: true,
                expectedSchemaVersion: PreviousSchemaVersion);
        if (verificationErrors.Count > 0)
        {
            throw new InvalidDataException(
                $"The schema 2 Atlasum database is incompatible: {string.Join("; ", verificationErrors)}");
        }

        var backupPath = SqliteDatabaseMaintenanceService.CreateMigrationBackup(
            databasePath,
            PreviousSchemaVersion);

        try
        {
            EnsureIncrementalScanSchema(connection, transaction);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO schema_migrations (
                    id, from_version, to_version, applied_at_utc, backup_path)
                VALUES (3, $fromVersion, $toVersion, $appliedAtUtc, $backupPath);

                PRAGMA user_version = 3;
                """;
            command.Parameters.AddWithValue("$fromVersion", PreviousSchemaVersion);
            command.Parameters.AddWithValue("$toVersion", SchemaVersion);
            command.Parameters.AddWithValue(
                "$appliedAtUtc",
                DateTimeOffset.UtcNow.ToString("O"));
            command.Parameters.AddWithValue("$backupPath", backupPath);
            command.ExecuteNonQuery();

            var migratedErrors =
                SqliteDatabaseMaintenanceService.VerifySchema(
                    connection,
                    requireIdentity: true,
                    requireComplete: true,
                    checkContent: true,
                    expectedSchemaVersion: SchemaVersion);
            if (migratedErrors.Count > 0)
            {
                throw new InvalidDataException(
                    $"The schema 3 migration is invalid: {string.Join("; ", migratedErrors)}");
            }

            transaction.Commit();
        }
        catch
        {
            transaction.Rollback();
            throw;
        }
    }

    private static FileStream AcquireMigrationLock(string databasePath)
    {
        var lockPath = databasePath + ".schema-migration.lock";
        for (var attempt = 0; attempt < 200; attempt++)
        {
            try
            {
                return new FileStream(
                    lockPath,
                    FileMode.OpenOrCreate,
                    FileAccess.ReadWrite,
                    FileShare.None,
                    1,
                    FileOptions.WriteThrough);
            }
            catch (IOException)
            {
                Thread.Sleep(25);
            }
        }

        throw new IOException(
            $"Another Atlasum host is migrating the database: {databasePath}");
    }

    private static void EnsureSchemaMigrationsTable(
        SqliteConnection connection,
        SqliteTransaction transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS schema_migrations (
                id INTEGER NOT NULL PRIMARY KEY,
                from_version INTEGER NOT NULL,
                to_version INTEGER NOT NULL,
                applied_at_utc TEXT NOT NULL,
                backup_path TEXT NULL
            );
            """;
        command.ExecuteNonQuery();
    }

    private static void EnsureStorageVolumeSchema(
        SqliteConnection connection,
        SqliteTransaction transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS storage_volumes (
                id INTEGER NOT NULL PRIMARY KEY,
                volume_identity TEXT NOT NULL UNIQUE COLLATE NOCASE,
                serial_number TEXT NULL,
                total_bytes INTEGER NOT NULL,
                display_name TEXT NOT NULL,
                first_seen_at_utc TEXT NOT NULL,
                last_seen_at_utc TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS ix_storage_volumes_last_seen
                ON storage_volumes (last_seen_at_utc DESC);
            """;
        command.ExecuteNonQuery();

        if (ReadTableNames(connection).Contains("scan_sessions") &&
            !ReadColumnNames(connection, "scan_sessions").Contains("storage_volume_id"))
        {
            command.CommandText =
                "ALTER TABLE scan_sessions ADD COLUMN storage_volume_id INTEGER NULL;";
            command.ExecuteNonQuery();
        }
    }

    private static void EnsureIncrementalScanSchema(
        SqliteConnection connection,
        SqliteTransaction transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        if (ReadTableNames(connection).Contains("scan_sessions") &&
            !ReadColumnNames(connection, "scan_sessions").Contains("base_scan_id"))
        {
            command.CommandText =
                "ALTER TABLE scan_sessions ADD COLUMN base_scan_id TEXT NULL;";
            command.ExecuteNonQuery();
        }

        if (ReadTableNames(connection).Contains("scan_files") &&
            !ReadColumnNames(connection, "scan_files").Contains("is_deleted"))
        {
            command.CommandText =
                "ALTER TABLE scan_files ADD COLUMN is_deleted INTEGER NOT NULL DEFAULT 0;";
            command.ExecuteNonQuery();
        }

        command.CommandText = """
            CREATE INDEX IF NOT EXISTS ix_scan_sessions_root_completed
                ON scan_sessions (root_path, completed_at_utc DESC);
            CREATE INDEX IF NOT EXISTS ix_scan_sessions_base
                ON scan_sessions (base_scan_id);
            """;
        command.ExecuteNonQuery();
    }

    private static HashSet<string> ReadTableNames(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT name FROM sqlite_master WHERE type = 'table';";
        using var reader = command.ExecuteReader();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (reader.Read())
        {
            names.Add(reader.GetString(0));
        }

        return names;
    }

    private static bool IsRecognizedLegacySchema(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%';";

        using var reader = command.ExecuteReader();
        var tableNames = new List<string>();
        while (reader.Read())
        {
            tableNames.Add(reader.GetString(0));
        }

        if (tableNames.Count == 0)
        {
            return true;
        }

        var repositoryTableGroups = new[]
        {
            new[] { "scan_sessions", "scan_files", "scan_errors" },
            new[]
            {
                "catalog_entries", "catalog_tags", "catalog_relations", "catalog_saved_views"
            },
            new[] { "operation_plans", "operation_journal" },
            new[] { "scan_profiles" }
        };
        var isComposedFromCompleteRepositoryGroups = tableNames.All(KnownTableNames.Contains)
            && repositoryTableGroups.All(group =>
            {
                var presentCount = tableNames.Count(group.Contains);
                return presentCount is 0 || presentCount == group.Length;
            });

        if (!isComposedFromCompleteRepositoryGroups)
        {
            return false;
        }

        foreach (var tableName in tableNames)
        {
            var expectedColumns = RequiredTableColumns[tableName].ToHashSet(StringComparer.OrdinalIgnoreCase);
            var actualColumns = ReadColumnNames(connection, tableName);
            if (tableName == "scan_sessions")
            {
                expectedColumns.Remove("is_completed");
                expectedColumns.Remove("storage_volume_id");
                expectedColumns.Remove("base_scan_id");
            }
            else if (tableName == "scan_files")
            {
                expectedColumns.Remove("is_deleted");
            }

            var allowedColumns = RequiredTableColumns[tableName]
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (!expectedColumns.IsSubsetOf(actualColumns) ||
                !actualColumns.IsSubsetOf(allowedColumns))
            {
                return false;
            }
        }

        return true;
    }

    private static HashSet<string> ReadColumnNames(SqliteConnection connection, string tableName)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA table_info({tableName});";

        using var reader = command.ExecuteReader();
        var columnNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (reader.Read())
        {
            columnNames.Add(reader.GetString(1));
        }

        return columnNames;
    }

    private static SqliteConnection OpenReadOnly(string databasePath)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString());
        connection.Open();
        return connection;
    }

    private static int ReadPragmaInteger(SqliteConnection connection, string pragmaName)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA {pragmaName};";
        return Convert.ToInt32(command.ExecuteScalar());
    }
}
