using System.Collections.Concurrent;
using Microsoft.Data.Sqlite;

namespace Atlasum.Infrastructure.Persistence;

internal static class SqliteDatabaseInitializer
{
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;
    private static readonly ConcurrentDictionary<string, object> PathLocks = new(
        PathComparer);
    private static readonly ConcurrentDictionary<string, byte> Initialized = new(
        PathComparer);

    public static void Ensure(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        SqliteProviderBootstrap.EnsureInitialized();
        var fullPath = Path.GetFullPath(databasePath);
        var pathLock = PathLocks.GetOrAdd(fullPath, _ => new object());
        lock (pathLock)
        {
            if (Initialized.ContainsKey(fullPath))
            {
                return;
            }

            var directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            using var schemaLock = SqliteSchemaMetadata.AcquireMigrationLock(fullPath);
            SqliteSchemaMetadata.ValidateExistingDatabase(fullPath);
            using var connection = new SqliteConnection(
                new SqliteConnectionStringBuilder
                {
                    DataSource = fullPath,
                    Mode = SqliteOpenMode.ReadWriteCreate,
                    ForeignKeys = true,
                    Pooling = false
                }.ToString());
            connection.Open();
            using var transaction = connection.BeginTransaction();
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = SchemaSql;
            command.ExecuteNonQuery();
            SqliteSchemaMetadata.StampWhenComplete(connection, transaction);
            transaction.Commit();
            Initialized.TryAdd(fullPath, 0);
        }
    }

    public static void Restore(string databasePath, Action restore)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        ArgumentNullException.ThrowIfNull(restore);
        var fullPath = Path.GetFullPath(databasePath);
        var pathLock = PathLocks.GetOrAdd(fullPath, _ => new object());
        lock (pathLock)
        {
            try
            {
                restore();
            }
            finally
            {
                Initialized.TryRemove(fullPath, out _);
            }
        }
    }

    private const string SchemaSql = """
        PRAGMA foreign_keys = ON;

        CREATE TABLE IF NOT EXISTS scan_sessions (
            id TEXT NOT NULL PRIMARY KEY,
            root_path TEXT NOT NULL,
            started_at_utc TEXT NOT NULL,
            completed_at_utc TEXT NOT NULL,
            is_completed INTEGER NOT NULL DEFAULT 1,
            storage_volume_id INTEGER NULL,
            base_scan_id TEXT NULL
        );

        CREATE TABLE IF NOT EXISTS scan_files (
            scan_id TEXT NOT NULL,
            relative_path TEXT NOT NULL,
            name TEXT NOT NULL,
            extension TEXT NOT NULL,
            size_bytes INTEGER NOT NULL,
            created_time_utc TEXT NOT NULL,
            last_write_time_utc TEXT NOT NULL,
            last_access_time_utc TEXT NOT NULL,
            attributes INTEGER NOT NULL,
            is_deleted INTEGER NOT NULL DEFAULT 0,
            PRIMARY KEY (scan_id, relative_path),
            FOREIGN KEY (scan_id) REFERENCES scan_sessions(id) ON DELETE CASCADE
        );

        CREATE TABLE IF NOT EXISTS scan_errors (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            scan_id TEXT NOT NULL,
            path TEXT NOT NULL,
            error_type TEXT NOT NULL,
            message TEXT NOT NULL,
            FOREIGN KEY (scan_id) REFERENCES scan_sessions(id) ON DELETE CASCADE
        );

        CREATE TABLE IF NOT EXISTS catalog_entries (
            item_path TEXT NOT NULL PRIMARY KEY COLLATE NOCASE,
            category_path TEXT NULL,
            note TEXT NULL,
            updated_at_utc TEXT NOT NULL
        );

        CREATE TABLE IF NOT EXISTS catalog_tags (
            item_path TEXT NOT NULL COLLATE NOCASE,
            tag TEXT NOT NULL COLLATE NOCASE,
            PRIMARY KEY (item_path, tag),
            FOREIGN KEY (item_path) REFERENCES catalog_entries(item_path) ON DELETE CASCADE
        );

        CREATE TABLE IF NOT EXISTS catalog_relations (
            source_item_path TEXT NOT NULL COLLATE NOCASE,
            target_item_path TEXT NOT NULL COLLATE NOCASE,
            relation_type TEXT NOT NULL COLLATE NOCASE,
            PRIMARY KEY (source_item_path, target_item_path, relation_type),
            FOREIGN KEY (source_item_path) REFERENCES catalog_entries(item_path) ON DELETE CASCADE
        );

        CREATE TABLE IF NOT EXISTS catalog_saved_views (
            id TEXT NOT NULL PRIMARY KEY,
            name TEXT NOT NULL COLLATE NOCASE UNIQUE,
            text_query TEXT NULL,
            category_path TEXT NULL,
            tag TEXT NULL,
            relation_type TEXT NULL,
            updated_at_utc TEXT NOT NULL
        );

        CREATE TABLE IF NOT EXISTS operation_plans (
            id TEXT NOT NULL PRIMARY KEY,
            operation_type INTEGER NOT NULL,
            scope_root_path TEXT NOT NULL,
            source_path TEXT NULL,
            destination_path TEXT NULL,
            expected_source_exists INTEGER NULL,
            expected_source_is_directory INTEGER NULL,
            expected_source_size_bytes INTEGER NULL,
            expected_source_last_write_time_utc TEXT NULL,
            expected_source_attributes INTEGER NULL,
            reason TEXT NULL,
            created_at_utc TEXT NOT NULL,
            status INTEGER NOT NULL
        );

        CREATE TABLE IF NOT EXISTS operation_journal (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            plan_id TEXT NOT NULL,
            occurred_at_utc TEXT NOT NULL,
            event_type TEXT NOT NULL,
            message TEXT NOT NULL,
            FOREIGN KEY (plan_id) REFERENCES operation_plans(id) ON DELETE CASCADE
        );

        CREATE TABLE IF NOT EXISTS scan_profiles (
            id TEXT NOT NULL PRIMARY KEY,
            name TEXT NOT NULL UNIQUE COLLATE NOCASE,
            root_path TEXT NOT NULL,
            include_hidden_and_system_files INTEGER NOT NULL,
            follow_reparse_points INTEGER NOT NULL,
            maximum_depth INTEGER NULL,
            excluded_directory_paths_json TEXT NOT NULL,
            updated_at_utc TEXT NOT NULL
        );

        CREATE TABLE IF NOT EXISTS storage_volumes (
            id INTEGER NOT NULL PRIMARY KEY,
            volume_identity TEXT NOT NULL UNIQUE COLLATE NOCASE,
            serial_number TEXT NULL,
            total_bytes INTEGER NOT NULL,
            display_name TEXT NOT NULL,
            first_seen_at_utc TEXT NOT NULL,
            last_seen_at_utc TEXT NOT NULL
        );

        CREATE INDEX IF NOT EXISTS ix_scan_sessions_completed_at
            ON scan_sessions (completed_at_utc DESC);
        CREATE INDEX IF NOT EXISTS ix_scan_sessions_root_completed
            ON scan_sessions (root_path, completed_at_utc DESC);
        CREATE INDEX IF NOT EXISTS ix_scan_files_extension
            ON scan_files (scan_id, extension COLLATE NOCASE);
        CREATE INDEX IF NOT EXISTS ix_scan_files_relative_path_order
            ON scan_files (scan_id, relative_path COLLATE NOCASE, relative_path COLLATE BINARY);
        CREATE INDEX IF NOT EXISTS ix_scan_files_size
            ON scan_files (scan_id, size_bytes DESC);
        CREATE INDEX IF NOT EXISTS ix_catalog_entries_category
            ON catalog_entries (category_path COLLATE NOCASE);
        CREATE INDEX IF NOT EXISTS ix_catalog_tags_tag
            ON catalog_tags (tag COLLATE NOCASE);
        CREATE INDEX IF NOT EXISTS ix_catalog_saved_views_updated_at
            ON catalog_saved_views (updated_at_utc DESC);
        CREATE INDEX IF NOT EXISTS ix_operation_plans_created_at
            ON operation_plans (created_at_utc DESC);
        CREATE INDEX IF NOT EXISTS ix_operation_journal_plan_id
            ON operation_journal (plan_id, id);
        CREATE INDEX IF NOT EXISTS ix_storage_volumes_last_seen
            ON storage_volumes (last_seen_at_utc DESC);
        """;
}
