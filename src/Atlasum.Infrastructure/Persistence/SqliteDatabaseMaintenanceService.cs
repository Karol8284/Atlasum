using Microsoft.Data.Sqlite;

namespace Atlasum.Infrastructure.Persistence;

/// <summary>
/// Creates and validates application-consistent backups of the local Atlasum SQLite database.
/// </summary>
public sealed class SqliteDatabaseMaintenanceService
{
    private readonly string _databasePath;

    /// <summary>
    /// Initializes maintenance for one local Atlasum database.
    /// </summary>
    public SqliteDatabaseMaintenanceService(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        SqliteProviderBootstrap.EnsureInitialized();
        _databasePath = Path.GetFullPath(databasePath);
    }

    /// <summary>
    /// Creates a verified backup without overwriting an existing file.
    /// </summary>
    public string Backup(string outputPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);

        var fullOutputPath = Path.GetFullPath(outputPath);
        EnsureDistinctPaths(_databasePath, fullOutputPath);
        EnsureSourceExists(_databasePath);
        EnsureVerificationPassed(_databasePath);
        EnsureOutputDirectoryExists(fullOutputPath);

        if (File.Exists(fullOutputPath))
        {
            throw new IOException($"The backup file already exists: {fullOutputPath}");
        }

        var temporaryPath = CreateTemporaryPath(fullOutputPath);
        try
        {
            CopyDatabase(_databasePath, temporaryPath);
            EnsureVerificationPassed(temporaryPath);
            File.Move(temporaryPath, fullOutputPath);
            return fullOutputPath;
        }
        finally
        {
            DeleteIfExists(temporaryPath);
        }
    }

    /// <summary>
    /// Verifies SQLite integrity and the minimum Atlasum schema required for recovery.
    /// </summary>
    public SqliteDatabaseVerificationResult Verify(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);

        var fullDatabasePath = Path.GetFullPath(databasePath);
        if (!File.Exists(fullDatabasePath))
        {
            return new SqliteDatabaseVerificationResult(false, [$"The database file does not exist: {fullDatabasePath}"]);
        }

        try
        {
            using var connection = OpenConnection(fullDatabasePath, SqliteOpenMode.ReadOnly);
            var schemaVersion = ReadPragmaInteger(connection, "user_version");
            var errors = VerifySchema(
                connection,
                requireIdentity: true,
                requireComplete: true,
                expectedSchemaVersion: schemaVersion);
            if (schemaVersion is not (
                    SqliteSchemaMetadata.LegacySchemaVersion or
                    SqliteSchemaMetadata.PreviousSchemaVersion or
                    SqliteSchemaMetadata.SchemaVersion))
            {
                errors.Add(
                    $"The Atlasum database schema version {schemaVersion} is not supported.");
            }

            return new SqliteDatabaseVerificationResult(errors.Count == 0, errors);
        }
        catch (Exception exception) when (exception is SqliteException or IOException or UnauthorizedAccessException)
        {
            return new SqliteDatabaseVerificationResult(false, [exception.Message]);
        }
    }

    internal static List<string> VerifySchema(
        SqliteConnection connection,
        bool requireIdentity,
        bool requireComplete,
        bool checkContent = true,
        int? expectedSchemaVersion = null)
    {
        var errors = checkContent ? ReadIntegrityErrors(connection) : [];
        var schemaVersionToValidate =
            expectedSchemaVersion ?? SqliteSchemaMetadata.SchemaVersion;
        if (requireIdentity)
        {
            if (ReadPragmaInteger(connection, "application_id") != SqliteSchemaMetadata.ApplicationId)
            {
                errors.Add("The database is not an Atlasum database.");
            }

            var schemaVersion =
                expectedSchemaVersion ?? SqliteSchemaMetadata.SchemaVersion;
            if (ReadPragmaInteger(connection, "user_version") != schemaVersion)
            {
                errors.Add($"The Atlasum database schema version must be {schemaVersion}.");
            }
        }

        var existingTableNames = ReadTableNames(connection);

        foreach (var (tableName, requiredColumns) in SqliteSchemaMetadata.RequiredTableColumns)
        {
            if (schemaVersionToValidate < SqliteSchemaMetadata.PreviousSchemaVersion &&
                tableName is "schema_migrations" or "storage_volumes")
            {
                continue;
            }

            if (!existingTableNames.Contains(tableName))
            {
                if (requireComplete)
                {
                    errors.Add($"The required Atlasum table is missing: {tableName}");
                }

                continue;
            }

            var existingColumns = ReadColumnNames(connection, tableName);
            foreach (var requiredColumn in requiredColumns)
            {
                if (schemaVersionToValidate < SqliteSchemaMetadata.PreviousSchemaVersion &&
                    tableName == "scan_sessions" &&
                    requiredColumn == "storage_volume_id")
                {
                    continue;
                }

                if (schemaVersionToValidate < SqliteSchemaMetadata.SchemaVersion &&
                    ((tableName == "scan_sessions" && requiredColumn == "base_scan_id") ||
                     (tableName == "scan_files" && requiredColumn == "is_deleted")))
                {
                    continue;
                }

                if (!existingColumns.Contains(requiredColumn))
                {
                    errors.Add($"The required Atlasum column is missing: {tableName}.{requiredColumn}");
                }
            }
        }

        errors.AddRange(ReadSchemaDefinitionErrors(
            connection,
            existingTableNames,
            expectedSchemaVersion));
        if (checkContent)
        {
            errors.AddRange(ReadForeignKeyErrors(connection));
        }

        errors.AddRange(ReadForeignKeyDefinitionErrors(connection, existingTableNames));
        errors.AddRange(ReadUniqueDefinitionErrors(connection, existingTableNames));
        return errors;
    }

    /// <summary>
    /// Restores a verified backup while preserving the current database if replacement fails.
    /// </summary>
    public void Restore(string backupPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(backupPath);

        var fullBackupPath = Path.GetFullPath(backupPath);
        EnsureDistinctPaths(_databasePath, fullBackupPath);
        EnsureVerificationPassed(fullBackupPath);
        EnsureDatabaseDirectoryExists(_databasePath);

        SqliteDatabaseInitializer.Restore(_databasePath, () => RestoreVerifiedBackup(fullBackupPath));
    }

    private void RestoreVerifiedBackup(string fullBackupPath)
    {
        var existingSidecar = FindExistingSidecar(_databasePath);
        if (existingSidecar is not null)
        {
            throw new IOException(
                $"Recovery cannot replace the active database while SQLite sidecar data exists: {existingSidecar}. " +
                "Close all Atlasum hosts and retry.");
        }

        if (!File.Exists(_databasePath) || Verify(_databasePath).IsValid)
        {
            RestoreDatabaseWithExclusiveLock(fullBackupPath, _databasePath);
            EnsureVerificationPassed(_databasePath);
            return;
        }

        var temporaryPath = CreateTemporaryPath(_databasePath);
        try
        {
            CopyDatabase(fullBackupPath, temporaryPath);
            EnsureVerificationPassed(temporaryPath);
            File.Replace(temporaryPath, _databasePath, destinationBackupFileName: null);
        }
        finally
        {
            DeleteIfExists(temporaryPath);
        }
    }

    private static void RestoreDatabaseWithExclusiveLock(
        string sourcePath,
        string destinationPath)
    {
        if (!File.Exists(destinationPath))
        {
            CopyDatabase(sourcePath, destinationPath);
            return;
        }

        using var source = OpenConnection(sourcePath, SqliteOpenMode.ReadOnly);
        using var destination = OpenConnection(destinationPath, SqliteOpenMode.ReadWrite);
        using var lockCommand = destination.CreateCommand();
        lockCommand.CommandText = """
            PRAGMA locking_mode = EXCLUSIVE;
            BEGIN EXCLUSIVE;
            COMMIT;
            """;
        lockCommand.ExecuteNonQuery();
        source.BackupDatabase(destination);
    }

    private void EnsureVerificationPassed(string databasePath)
    {
        var result = Verify(databasePath);
        if (!result.IsValid)
        {
            throw new InvalidDataException(
                $"The Atlasum database could not be verified: {string.Join("; ", result.Errors)}");
        }
    }

    private static void CopyDatabase(string sourcePath, string destinationPath)
    {
        using var source = OpenConnection(sourcePath, SqliteOpenMode.ReadOnly);
        using var destination = OpenConnection(destinationPath, SqliteOpenMode.ReadWriteCreate);
        source.BackupDatabase(destination);
    }

    internal static string CreateMigrationBackup(
        string databasePath,
        int sourceSchemaVersion)
    {
        var fullPath = Path.GetFullPath(databasePath);
        var timestamp = DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss-fffffff");
        var outputPath =
            $"{fullPath}.before-schema-{sourceSchemaVersion}-{timestamp}.db";
        EnsureSourceExists(fullPath);
        var temporaryPath = CreateTemporaryPath(outputPath);
        try
        {
            CopyDatabase(fullPath, temporaryPath);
            using (var connection = OpenConnection(temporaryPath, SqliteOpenMode.ReadOnly))
            {
                var errors = VerifySchema(
                    connection,
                    requireIdentity: true,
                    requireComplete: true,
                    checkContent: true,
                    expectedSchemaVersion: sourceSchemaVersion);
                if (errors.Count > 0)
                {
                    throw new InvalidDataException(
                        $"The pre-migration database backup is invalid: {string.Join("; ", errors)}");
                }
            }

            File.Move(temporaryPath, outputPath);
            return outputPath;
        }
        finally
        {
            DeleteIfExists(temporaryPath);
        }
    }

    private static SqliteConnection OpenConnection(string databasePath, SqliteOpenMode mode)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = mode,
            Pooling = false
        }.ToString());
        connection.Open();
        return connection;
    }

    private static List<string> ReadIntegrityErrors(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA integrity_check;";

        using var reader = command.ExecuteReader();
        var errors = new List<string>();
        while (reader.Read())
        {
            var result = reader.GetString(0);
            if (!string.Equals(result, "ok", StringComparison.OrdinalIgnoreCase))
            {
                errors.Add(result);
            }
        }

        return errors;
    }

    private static HashSet<string> ReadTableNames(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table';";

        using var reader = command.ExecuteReader();
        var tableNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (reader.Read())
        {
            tableNames.Add(reader.GetString(0));
        }

        return tableNames;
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

    private static int ReadPragmaInteger(SqliteConnection connection, string pragmaName)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA {pragmaName};";
        return Convert.ToInt32(command.ExecuteScalar());
    }

    private static IEnumerable<string> ReadSchemaDefinitionErrors(
        SqliteConnection connection,
        HashSet<string> existingTableNames,
        int? expectedSchemaVersion)
    {
        var schemaVersionToValidate =
            expectedSchemaVersion ?? SqliteSchemaMetadata.SchemaVersion;
        var expectedDefinitions = new Dictionary<string, IReadOnlyList<ExpectedColumn>>
        {
            ["scan_sessions"] =
            [
                new("id", "TEXT", true, 1),
                new("root_path", "TEXT", true),
                new("started_at_utc", "TEXT", true),
                new("completed_at_utc", "TEXT", true),
                new("is_completed", "INTEGER", true),
                new("storage_volume_id", "INTEGER", false),
                new("base_scan_id", "TEXT", false)
            ],
            ["scan_files"] =
            [
                new("scan_id", "TEXT", true, 1),
                new("relative_path", "TEXT", true, 2),
                new("name", "TEXT", true),
                new("extension", "TEXT", true),
                new("size_bytes", "INTEGER", true),
                new("created_time_utc", "TEXT", true),
                new("last_write_time_utc", "TEXT", true),
                new("last_access_time_utc", "TEXT", true),
                new("attributes", "INTEGER", true),
                new("is_deleted", "INTEGER", true)
            ],
            ["scan_errors"] =
            [
                new("id", "INTEGER", false, 1),
                new("scan_id", "TEXT", true),
                new("path", "TEXT", true),
                new("error_type", "TEXT", true),
                new("message", "TEXT", true)
            ],
            ["catalog_entries"] =
            [
                new("item_path", "TEXT", true, 1),
                new("category_path", "TEXT", false),
                new("note", "TEXT", false),
                new("updated_at_utc", "TEXT", true)
            ],
            ["catalog_tags"] =
            [
                new("item_path", "TEXT", true, 1),
                new("tag", "TEXT", true, 2)
            ],
            ["catalog_relations"] =
            [
                new("source_item_path", "TEXT", true, 1),
                new("target_item_path", "TEXT", true, 2),
                new("relation_type", "TEXT", true, 3)
            ],
            ["catalog_saved_views"] =
            [
                new("id", "TEXT", true, 1),
                new("name", "TEXT", true),
                new("text_query", "TEXT", false),
                new("category_path", "TEXT", false),
                new("tag", "TEXT", false),
                new("relation_type", "TEXT", false),
                new("updated_at_utc", "TEXT", true)
            ],
            ["operation_plans"] =
            [
                new("id", "TEXT", true, 1),
                new("operation_type", "INTEGER", true),
                new("scope_root_path", "TEXT", true),
                new("source_path", "TEXT", false),
                new("destination_path", "TEXT", false),
                new("expected_source_exists", "INTEGER", false),
                new("expected_source_is_directory", "INTEGER", false),
                new("expected_source_size_bytes", "INTEGER", false),
                new("expected_source_last_write_time_utc", "TEXT", false),
                new("expected_source_attributes", "INTEGER", false),
                new("reason", "TEXT", false),
                new("created_at_utc", "TEXT", true),
                new("status", "INTEGER", true)
            ],
            ["operation_journal"] =
            [
                new("id", "INTEGER", false, 1),
                new("plan_id", "TEXT", true),
                new("occurred_at_utc", "TEXT", true),
                new("event_type", "TEXT", true),
                new("message", "TEXT", true)
            ],
            ["scan_profiles"] =
            [
                new("id", "TEXT", true, 1),
                new("name", "TEXT", true),
                new("root_path", "TEXT", true),
                new("include_hidden_and_system_files", "INTEGER", true),
                new("follow_reparse_points", "INTEGER", true),
                new("maximum_depth", "INTEGER", false),
                new("excluded_directory_paths_json", "TEXT", true),
                new("updated_at_utc", "TEXT", true)
            ],
            ["schema_migrations"] =
            [
                new("id", "INTEGER", true, 1),
                new("from_version", "INTEGER", true),
                new("to_version", "INTEGER", true),
                new("applied_at_utc", "TEXT", true),
                new("backup_path", "TEXT", false)
            ],
            ["storage_volumes"] =
            [
                new("id", "INTEGER", true, 1),
                new("volume_identity", "TEXT", true),
                new("serial_number", "TEXT", false),
                new("total_bytes", "INTEGER", true),
                new("display_name", "TEXT", true),
                new("first_seen_at_utc", "TEXT", true),
                new("last_seen_at_utc", "TEXT", true)
            ]
        };

        foreach (var (tableName, expectedColumns) in expectedDefinitions)
        {
            if (!existingTableNames.Contains(tableName))
            {
                continue;
            }

            var actualColumns = ReadColumnDefinitions(connection, tableName);
            foreach (var expected in expectedColumns)
            {
                if (schemaVersionToValidate < SqliteSchemaMetadata.PreviousSchemaVersion &&
                    tableName == "scan_sessions" &&
                    expected.Name == "storage_volume_id")
                {
                    continue;
                }

                if (schemaVersionToValidate < SqliteSchemaMetadata.SchemaVersion &&
                    ((tableName == "scan_sessions" && expected.Name == "base_scan_id") ||
                     (tableName == "scan_files" && expected.Name == "is_deleted")))
                {
                    continue;
                }

                if (!actualColumns.TryGetValue(expected.Name, out var actual)
                    || !string.Equals(actual.Type, expected.Type, StringComparison.OrdinalIgnoreCase)
                    || actual.PrimaryKeyPosition != expected.PrimaryKeyPosition
                    || (expected.IsNotNull && !actual.IsNotNull))
                {
                    yield return
                        $"The Atlasum column definition is incompatible: {tableName}.{expected.Name}";
                }
            }
        }
    }

    private static Dictionary<string, ActualColumn> ReadColumnDefinitions(
        SqliteConnection connection,
        string tableName)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA table_info({tableName});";

        using var reader = command.ExecuteReader();
        var columns = new Dictionary<string, ActualColumn>(StringComparer.OrdinalIgnoreCase);
        while (reader.Read())
        {
            columns.Add(
                reader.GetString(1),
                new ActualColumn(
                    reader.GetString(2),
                    reader.GetInt32(3) != 0,
                    reader.GetInt32(5)));
        }

        return columns;
    }

    private static IEnumerable<string> ReadForeignKeyErrors(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA foreign_key_check;";

        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            yield return $"Foreign-key violation in table {reader.GetString(0)} for row {reader.GetValue(1)}.";
        }
    }

    private static IEnumerable<string> ReadForeignKeyDefinitionErrors(
        SqliteConnection connection,
        HashSet<string> existingTableNames)
    {
        var expectedForeignKeys = new Dictionary<string, (string From, string Table, string To, string OnDelete)[]>
        {
            ["scan_files"] = [("scan_id", "scan_sessions", "id", "CASCADE")],
            ["scan_errors"] = [("scan_id", "scan_sessions", "id", "CASCADE")],
            ["catalog_tags"] = [("item_path", "catalog_entries", "item_path", "CASCADE")],
            ["catalog_relations"] = [("source_item_path", "catalog_entries", "item_path", "CASCADE")],
            ["operation_journal"] = [("plan_id", "operation_plans", "id", "CASCADE")]
        };

        foreach (var (tableName, expectedKeys) in expectedForeignKeys)
        {
            if (!existingTableNames.Contains(tableName))
            {
                continue;
            }

            var actualKeys = ReadForeignKeys(connection, tableName);
            foreach (var expectedKey in expectedKeys)
            {
                if (!actualKeys.Contains(expectedKey))
                {
                    yield return
                        $"The required Atlasum foreign key is missing: {tableName}.{expectedKey.From}";
                }
            }
        }
    }

    private static HashSet<(string From, string Table, string To, string OnDelete)> ReadForeignKeys(
        SqliteConnection connection,
        string tableName)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA foreign_key_list({tableName});";

        using var reader = command.ExecuteReader();
        var foreignKeys = new HashSet<(string From, string Table, string To, string OnDelete)>();
        while (reader.Read())
        {
            foreignKeys.Add((
                reader.GetString(3),
                reader.GetString(2),
                reader.GetString(4),
                reader.GetString(6)));
        }

        return foreignKeys;
    }

    private static IEnumerable<string> ReadUniqueDefinitionErrors(
        SqliteConnection connection,
        HashSet<string> existingTableNames)
    {
        var requiredUniqueColumns = new Dictionary<string, string[]>
        {
            ["catalog_saved_views"] = ["name"],
            ["scan_profiles"] = ["name"],
            ["storage_volumes"] = ["volume_identity"]
        };

        foreach (var (tableName, columns) in requiredUniqueColumns)
        {
            if (existingTableNames.Contains(tableName) && !HasUniqueIndex(connection, tableName, columns))
            {
                yield return $"The required Atlasum unique constraint is missing: {tableName}.{string.Join(',', columns)}";
            }
        }
    }

    private static bool HasUniqueIndex(
        SqliteConnection connection,
        string tableName,
        IReadOnlyList<string> requiredColumns)
    {
        using var indexListCommand = connection.CreateCommand();
        indexListCommand.CommandText = $"PRAGMA index_list({tableName});";

        using var indexReader = indexListCommand.ExecuteReader();
        var indexNames = new List<string>();
        while (indexReader.Read())
        {
            if (indexReader.GetInt32(2) != 0)
            {
                indexNames.Add(indexReader.GetString(1));
            }
        }

        indexReader.Close();
        foreach (var indexName in indexNames)
        {
            using var indexInfoCommand = connection.CreateCommand();
            indexInfoCommand.CommandText = $"PRAGMA index_info({indexName});";
            using var indexInfoReader = indexInfoCommand.ExecuteReader();
            var actualColumns = new List<string>();
            while (indexInfoReader.Read())
            {
                actualColumns.Add(indexInfoReader.GetString(2));
            }

            if (actualColumns.SequenceEqual(requiredColumns, StringComparer.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private sealed record ExpectedColumn(
        string Name,
        string Type,
        bool IsNotNull,
        int PrimaryKeyPosition = 0);

    private sealed record ActualColumn(
        string Type,
        bool IsNotNull,
        int PrimaryKeyPosition);

    private static void EnsureSourceExists(string path)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException("The Atlasum database does not exist.", path);
        }
    }

    private static void EnsureDistinctPaths(string firstPath, string secondPath)
    {
        if (PathsEqual(firstPath, secondPath))
        {
            throw new ArgumentException("The active Atlasum database and maintenance file must be different files.");
        }
    }

    private static bool PathsEqual(string firstPath, string secondPath)
    {
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        return string.Equals(Path.GetFullPath(firstPath), Path.GetFullPath(secondPath), comparison);
    }

    private static void EnsureOutputDirectoryExists(string path)
    {
        var directoryPath = Path.GetDirectoryName(path);
        if (string.IsNullOrWhiteSpace(directoryPath))
        {
            throw new ArgumentException("The maintenance path must include a parent directory.", nameof(path));
        }

        if (!Directory.Exists(directoryPath))
        {
            throw new DirectoryNotFoundException($"The parent directory does not exist: {directoryPath}");
        }
    }

    private static void EnsureDatabaseDirectoryExists(string path)
    {
        var directoryPath = Path.GetDirectoryName(path);
        if (string.IsNullOrWhiteSpace(directoryPath))
        {
            throw new ArgumentException("The database path must include a parent directory.", nameof(path));
        }

        Directory.CreateDirectory(directoryPath);
    }

    private static string CreateTemporaryPath(string targetPath)
    {
        var directoryPath = Path.GetDirectoryName(targetPath)!;
        return Path.Combine(directoryPath, $".{Path.GetFileName(targetPath)}.{Guid.NewGuid():N}.tmp");
    }

    private static string? FindExistingSidecar(string databasePath)
    {
        foreach (var suffix in new[] { "-wal", "-shm", "-journal" })
        {
            var sidecarPath = databasePath + suffix;
            if (File.Exists(sidecarPath))
            {
                return sidecarPath;
            }
        }

        return null;
    }

    private static void DeleteIfExists(string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }
}
