using Microsoft.Data.Sqlite;

namespace Atlasum.Infrastructure.Persistence;

internal static class SqliteSchemaMetadata
{
    public const int ApplicationId = 0x41544C53;
    public const int SchemaVersion = 1;

    public static readonly IReadOnlyDictionary<string, string[]> RequiredTableColumns =
        new Dictionary<string, string[]>
        {
            ["scan_sessions"] =
            [
                "id", "root_path", "started_at_utc", "completed_at_utc", "is_completed"
            ],
            ["scan_files"] =
            [
                "scan_id", "relative_path", "name", "extension", "size_bytes",
                "created_time_utc", "last_write_time_utc", "last_access_time_utc", "attributes"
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
        "scan_profiles"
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
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false
        }.ToString());
        connection.Open();

        var needsCompletionColumn = !ReadColumnNames(connection, "scan_sessions").Contains("is_completed");
        var errors = SqliteDatabaseMaintenanceService.VerifySchema(
            connection,
            requireIdentity: false,
            requireComplete: false);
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
            if (expectedColumns.SetEquals(actualColumns))
            {
                continue;
            }

            if (tableName == "scan_sessions")
            {
                expectedColumns.Remove("is_completed");
            }

            if (!expectedColumns.SetEquals(actualColumns))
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
