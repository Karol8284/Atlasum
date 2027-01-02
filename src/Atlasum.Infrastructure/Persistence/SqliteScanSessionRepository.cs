using Atlasum.Core.Inventory;
using Atlasum.Core.Persistence;
using Microsoft.Data.Sqlite;

namespace Atlasum.Infrastructure.Persistence;

/// <summary>
/// Stores inventory sessions in a local SQLite database.
/// </summary>
public sealed class SqliteScanSessionRepository : IIncrementalScanSessionRepository, IScanMediaRepository
{
    private readonly string _connectionString;

    /// <summary>
    /// Initializes the local database schema when it does not yet exist.
    /// </summary>
    public SqliteScanSessionRepository(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        SqliteProviderBootstrap.EnsureInitialized();

        var fullDatabasePath = Path.GetFullPath(databasePath);
        var databaseDirectory = Path.GetDirectoryName(fullDatabasePath);

        if (!string.IsNullOrWhiteSpace(databaseDirectory))
        {
            Directory.CreateDirectory(databaseDirectory);
        }

        SqliteSchemaMetadata.ValidateExistingDatabase(fullDatabasePath);

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = fullDatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            ForeignKeys = true,
            Pooling = false
        }.ToString();

        InitializeSchema();
    }

    /// <inheritdoc />
    public void Save(ScanSession session)
    {
        ArgumentNullException.ThrowIfNull(session);

        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();

        InsertSession(connection, transaction, session);

        foreach (var file in session.Files)
        {
            InsertFile(connection, transaction, session.Id, file);
        }

        foreach (var error in session.Errors)
        {
            InsertError(connection, transaction, session.Id, error);
        }

        transaction.Commit();
    }

    /// <inheritdoc />
    public IIncrementalScanSessionWriter Begin(string rootPath, DateTime startedAtUtc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);

        var scanId = Guid.NewGuid();
        var normalizedRootPath = Path.GetFullPath(rootPath);
        var normalizedStartedAtUtc = startedAtUtc.ToUniversalTime();

        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();
        InsertIncompleteSession(connection, transaction, scanId, normalizedRootPath, normalizedStartedAtUtc);
        transaction.Commit();

        return new IncrementalScanSessionWriter(_connectionString, scanId);
    }

    /// <inheritdoc />
    public IReadOnlyList<IncompleteScanSessionSummary> ListIncomplete(int take)
    {
        if (take <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(take), "The number of sessions must be greater than zero.");
        }

        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT
                sessions.id,
                sessions.root_path,
                sessions.started_at_utc,
                (SELECT COUNT(*) FROM scan_files WHERE scan_id = sessions.id),
                (SELECT COALESCE(SUM(size_bytes), 0) FROM scan_files WHERE scan_id = sessions.id),
                (SELECT COUNT(*) FROM scan_errors WHERE scan_id = sessions.id)
            FROM scan_sessions AS sessions
            WHERE sessions.is_completed = 0
            ORDER BY sessions.started_at_utc DESC, sessions.id DESC
            LIMIT $take;
            """;
        command.Parameters.AddWithValue("$take", take);

        using var reader = command.ExecuteReader();
        var sessions = new List<IncompleteScanSessionSummary>();

        while (reader.Read())
        {
            sessions.Add(new IncompleteScanSessionSummary(
                Guid.Parse(reader.GetString(0)),
                reader.GetString(1),
                DateTime.Parse(reader.GetString(2), null, System.Globalization.DateTimeStyles.RoundtripKind),
                reader.GetInt64(3),
                reader.GetInt64(4),
                reader.GetInt64(5)));
        }

        return sessions;
    }

    /// <inheritdoc />
    public bool DiscardIncomplete(Guid scanId)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM scan_sessions WHERE id = $id AND is_completed = 0;";
        command.Parameters.AddWithValue("$id", scanId.ToString("D"));
        return command.ExecuteNonQuery() == 1;
    }

    /// <inheritdoc />
    public ScanSession? Get(Guid scanId)
    {
        using var connection = OpenConnection();
        return GetById(connection, scanId);
    }

    /// <inheritdoc />
    public ScanSession? GetLatest()
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id
            FROM scan_sessions
            WHERE is_completed = 1
            ORDER BY completed_at_utc DESC, id DESC
            LIMIT 1;
            """;

        var value = command.ExecuteScalar();
        return value is string valueAsString && Guid.TryParse(valueAsString, out var scanId)
            ? GetById(connection, scanId)
            : null;
    }

    /// <inheritdoc />
    public IReadOnlyList<ScanSessionSummary> ListRecent(int take)
    {
        if (take <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(take), "The number of sessions must be greater than zero.");
        }

        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT
                sessions.id,
                sessions.root_path,
                sessions.started_at_utc,
                sessions.completed_at_utc,
                (SELECT COUNT(*) FROM scan_files WHERE scan_id = sessions.id),
                (SELECT COALESCE(SUM(size_bytes), 0) FROM scan_files WHERE scan_id = sessions.id),
                (SELECT COUNT(*) FROM scan_errors WHERE scan_id = sessions.id)
            FROM scan_sessions AS sessions
            WHERE sessions.is_completed = 1
            ORDER BY sessions.completed_at_utc DESC, sessions.id DESC
            LIMIT $take;
            """;
        command.Parameters.AddWithValue("$take", take);

        using var reader = command.ExecuteReader();
        var summaries = new List<ScanSessionSummary>();

        while (reader.Read())
        {
            summaries.Add(new ScanSessionSummary(
                Guid.Parse(reader.GetString(0)),
                reader.GetString(1),
                DateTime.Parse(reader.GetString(2), null, System.Globalization.DateTimeStyles.RoundtripKind),
                DateTime.Parse(reader.GetString(3), null, System.Globalization.DateTimeStyles.RoundtripKind),
                reader.GetInt64(4),
                reader.GetInt64(5),
                reader.GetInt64(6)));
        }

        return summaries;
    }

    /// <inheritdoc />
    public ScanMediaPage GetMediaPage(
        Guid scanId,
        int offset,
        int itemLimit)
    {
        if (offset < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(offset));
        }
        if (itemLimit <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(itemLimit));
        }

        using var connection = OpenConnection();
        using var sessionCommand = connection.CreateCommand();
        sessionCommand.CommandText = """
            SELECT root_path
            FROM scan_sessions
            WHERE id = $scanId AND is_completed = 1;
            """;
        sessionCommand.Parameters.AddWithValue("$scanId", scanId.ToString("D"));
        var rootPath = sessionCommand.ExecuteScalar() as string;
        if (rootPath is null)
        {
            throw new InvalidOperationException($"Completed scan was not found: {scanId:D}");
        }

        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT relative_path, name, extension, size_bytes,
                   created_time_utc, last_write_time_utc, last_access_time_utc, attributes
            FROM scan_files
            WHERE scan_id = $scanId
              AND extension COLLATE NOCASE IN (
                  '.jpg', '.jpeg', '.png', '.gif', '.webp'
              )
            ORDER BY last_write_time_utc DESC, relative_path COLLATE NOCASE
            LIMIT $itemLimit OFFSET $offset;
            """;
        command.Parameters.AddWithValue("$scanId", scanId.ToString("D"));
        command.Parameters.AddWithValue("$itemLimit", itemLimit + 1);
        command.Parameters.AddWithValue("$offset", offset);

        using var reader = command.ExecuteReader();
        var fetchedItems = new List<FileRecord>(itemLimit + 1);
        while (reader.Read())
        {
            fetchedItems.Add(new FileRecord(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetInt64(3),
                DateTime.Parse(reader.GetString(4), null,
                    System.Globalization.DateTimeStyles.RoundtripKind),
                DateTime.Parse(reader.GetString(5), null,
                    System.Globalization.DateTimeStyles.RoundtripKind),
                DateTime.Parse(reader.GetString(6), null,
                    System.Globalization.DateTimeStyles.RoundtripKind),
                (FileAttributes)reader.GetInt32(7)));
        }

        var hasMoreItems = fetchedItems.Count > itemLimit;
        var items = hasMoreItems
            ? fetchedItems.Take(itemLimit).ToArray()
            : fetchedItems.ToArray();
        return new ScanMediaPage(scanId, rootPath, items, hasMoreItems);
    }

    private ScanSession? GetById(SqliteConnection connection, Guid scanId)
    {
        using var sessionCommand = connection.CreateCommand();
        sessionCommand.CommandText = """
            SELECT root_path, started_at_utc, completed_at_utc
            FROM scan_sessions
            WHERE id = $id AND is_completed = 1;
            """;
        sessionCommand.Parameters.AddWithValue("$id", scanId.ToString("D"));

        using var reader = sessionCommand.ExecuteReader();

        if (!reader.Read())
        {
            return null;
        }

        var rootPath = reader.GetString(0);
        var startedAtUtc = DateTime.Parse(reader.GetString(1), null, System.Globalization.DateTimeStyles.RoundtripKind);
        var completedAtUtc = DateTime.Parse(reader.GetString(2), null, System.Globalization.DateTimeStyles.RoundtripKind);

        return new ScanSession(
            scanId,
            rootPath,
            startedAtUtc,
            completedAtUtc,
            GetFiles(connection, scanId),
            GetErrors(connection, scanId));
    }

    private static IReadOnlyList<FileRecord> GetFiles(SqliteConnection connection, Guid scanId)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT relative_path, name, extension, size_bytes, created_time_utc,
                   last_write_time_utc, last_access_time_utc, attributes
            FROM scan_files
            WHERE scan_id = $scanId
            ORDER BY relative_path COLLATE NOCASE;
            """;
        command.Parameters.AddWithValue("$scanId", scanId.ToString("D"));

        using var reader = command.ExecuteReader();
        var files = new List<FileRecord>();

        while (reader.Read())
        {
            files.Add(new FileRecord(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetInt64(3),
                DateTime.Parse(reader.GetString(4), null, System.Globalization.DateTimeStyles.RoundtripKind),
                DateTime.Parse(reader.GetString(5), null, System.Globalization.DateTimeStyles.RoundtripKind),
                DateTime.Parse(reader.GetString(6), null, System.Globalization.DateTimeStyles.RoundtripKind),
                (FileAttributes)reader.GetInt32(7)));
        }

        return files;
    }

    private static IReadOnlyList<ScanError> GetErrors(SqliteConnection connection, Guid scanId)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT path, error_type, message
            FROM scan_errors
            WHERE scan_id = $scanId
            ORDER BY id;
            """;
        command.Parameters.AddWithValue("$scanId", scanId.ToString("D"));

        using var reader = command.ExecuteReader();
        var errors = new List<ScanError>();

        while (reader.Read())
        {
            errors.Add(new ScanError(reader.GetString(0), reader.GetString(1), reader.GetString(2)));
        }

        return errors;
    }

    private static void InsertSession(SqliteConnection connection, SqliteTransaction transaction, ScanSession session)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO scan_sessions (id, root_path, started_at_utc, completed_at_utc, is_completed)
            VALUES ($id, $rootPath, $startedAtUtc, $completedAtUtc, 1);
            """;
        command.Parameters.AddWithValue("$id", session.Id.ToString("D"));
        command.Parameters.AddWithValue("$rootPath", session.RootPath);
        command.Parameters.AddWithValue("$startedAtUtc", session.StartedAtUtc.ToString("O"));
        command.Parameters.AddWithValue("$completedAtUtc", session.CompletedAtUtc.ToString("O"));
        command.ExecuteNonQuery();
    }

    private static void InsertIncompleteSession(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid scanId,
        string rootPath,
        DateTime startedAtUtc)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO scan_sessions (id, root_path, started_at_utc, completed_at_utc, is_completed)
            VALUES ($id, $rootPath, $startedAtUtc, $completedAtUtc, 0);
            """;
        command.Parameters.AddWithValue("$id", scanId.ToString("D"));
        command.Parameters.AddWithValue("$rootPath", rootPath);
        command.Parameters.AddWithValue("$startedAtUtc", startedAtUtc.ToString("O"));
        command.Parameters.AddWithValue("$completedAtUtc", startedAtUtc.ToString("O"));
        command.ExecuteNonQuery();
    }

    private static void InsertFile(SqliteConnection connection, SqliteTransaction transaction, Guid scanId, FileRecord file)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO scan_files (
                scan_id, relative_path, name, extension, size_bytes, created_time_utc,
                last_write_time_utc, last_access_time_utc, attributes)
            VALUES (
                $scanId, $relativePath, $name, $extension, $sizeBytes, $createdTimeUtc,
                $lastWriteTimeUtc, $lastAccessTimeUtc, $attributes);
            """;
        command.Parameters.AddWithValue("$scanId", scanId.ToString("D"));
        command.Parameters.AddWithValue("$relativePath", file.RelativePath);
        command.Parameters.AddWithValue("$name", file.Name);
        command.Parameters.AddWithValue("$extension", file.Extension);
        command.Parameters.AddWithValue("$sizeBytes", file.SizeBytes);
        command.Parameters.AddWithValue("$createdTimeUtc", file.CreatedTimeUtc.ToString("O"));
        command.Parameters.AddWithValue("$lastWriteTimeUtc", file.LastWriteTimeUtc.ToString("O"));
        command.Parameters.AddWithValue("$lastAccessTimeUtc", file.LastAccessTimeUtc.ToString("O"));
        command.Parameters.AddWithValue("$attributes", (int)file.Attributes);
        command.ExecuteNonQuery();
    }

    private static void InsertError(SqliteConnection connection, SqliteTransaction transaction, Guid scanId, ScanError error)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO scan_errors (scan_id, path, error_type, message)
            VALUES ($scanId, $path, $errorType, $message);
            """;
        command.Parameters.AddWithValue("$scanId", scanId.ToString("D"));
        command.Parameters.AddWithValue("$path", error.Path);
        command.Parameters.AddWithValue("$errorType", error.ErrorType);
        command.Parameters.AddWithValue("$message", error.Message);
        command.ExecuteNonQuery();
    }

    private SqliteConnection OpenConnection()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }

    private void InitializeSchema()
    {
        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            PRAGMA foreign_keys = ON;

            CREATE TABLE IF NOT EXISTS scan_sessions (
                id TEXT NOT NULL PRIMARY KEY,
                root_path TEXT NOT NULL,
                started_at_utc TEXT NOT NULL,
                completed_at_utc TEXT NOT NULL,
                is_completed INTEGER NOT NULL DEFAULT 1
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

            CREATE INDEX IF NOT EXISTS ix_scan_sessions_completed_at
                ON scan_sessions (completed_at_utc DESC);
            CREATE INDEX IF NOT EXISTS ix_scan_files_extension
                ON scan_files (scan_id, extension COLLATE NOCASE);
            CREATE INDEX IF NOT EXISTS ix_scan_files_size
                ON scan_files (scan_id, size_bytes DESC);
            CREATE INDEX IF NOT EXISTS ix_scan_files_media_page
                ON scan_files (
                    scan_id,
                    extension COLLATE NOCASE,
                    last_write_time_utc DESC,
                    relative_path COLLATE NOCASE
                );
            """;
        command.ExecuteNonQuery();
        EnsureCompletionColumn(connection, transaction);
        SqliteSchemaMetadata.StampWhenComplete(connection, transaction);
        transaction.Commit();
    }

    private static void EnsureCompletionColumn(
        SqliteConnection connection,
        SqliteTransaction transaction)
    {
        var hasCompletionColumn = false;
        {
            using var pragmaCommand = connection.CreateCommand();
            pragmaCommand.Transaction = transaction;
            pragmaCommand.CommandText = "PRAGMA table_info(scan_sessions);";
            using var reader = pragmaCommand.ExecuteReader();

            while (reader.Read())
            {
                if (string.Equals(reader.GetString(1), "is_completed", StringComparison.OrdinalIgnoreCase))
                {
                    hasCompletionColumn = true;
                    break;
                }
            }
        }

        if (hasCompletionColumn)
        {
            return;
        }

        using var alterCommand = connection.CreateCommand();
        alterCommand.Transaction = transaction;
        alterCommand.CommandText = "ALTER TABLE scan_sessions ADD COLUMN is_completed INTEGER NOT NULL DEFAULT 1;";
        alterCommand.ExecuteNonQuery();
    }

    private sealed class IncrementalScanSessionWriter : IIncrementalScanSessionWriter
    {
        private readonly string _connectionString;
        private bool _completed;
        private bool _disposed;

        public IncrementalScanSessionWriter(string connectionString, Guid scanId)
        {
            _connectionString = connectionString;
            ScanId = scanId;
        }

        public Guid ScanId { get; }

        public void Append(IReadOnlyList<FileRecord> files, IReadOnlyList<ScanError> errors)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ArgumentNullException.ThrowIfNull(files);
            ArgumentNullException.ThrowIfNull(errors);

            if (_completed)
            {
                throw new InvalidOperationException("A completed scan session cannot receive more facts.");
            }

            if (files.Count == 0 && errors.Count == 0)
            {
                return;
            }

            using var connection = OpenConnection();
            using var transaction = connection.BeginTransaction();

            foreach (var file in files)
            {
                InsertFile(connection, transaction, ScanId, file);
            }

            foreach (var error in errors)
            {
                InsertError(connection, transaction, ScanId, error);
            }

            transaction.Commit();
        }

        public void Complete(DateTime completedAtUtc)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (_completed)
            {
                throw new InvalidOperationException("The scan session is already complete.");
            }

            using var connection = OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE scan_sessions
                SET completed_at_utc = $completedAtUtc,
                    is_completed = 1
                WHERE id = $id AND is_completed = 0;
                """;
            command.Parameters.AddWithValue("$completedAtUtc", completedAtUtc.ToUniversalTime().ToString("O"));
            command.Parameters.AddWithValue("$id", ScanId.ToString("D"));

            if (command.ExecuteNonQuery() != 1)
            {
                throw new InvalidOperationException("The incremental scan session no longer exists or is already complete.");
            }

            _completed = true;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (_completed)
            {
                return;
            }

            try
            {
                using var connection = OpenConnection();
                using var command = connection.CreateCommand();
                command.CommandText = "DELETE FROM scan_sessions WHERE id = $id AND is_completed = 0;";
                command.Parameters.AddWithValue("$id", ScanId.ToString("D"));
                command.ExecuteNonQuery();
            }
            catch (SqliteException)
            {
                // Dispose must not hide the original scan or cancellation failure.
            }
        }

        private SqliteConnection OpenConnection()
        {
            var connection = new SqliteConnection(_connectionString);
            connection.Open();
            return connection;
        }
    }
}