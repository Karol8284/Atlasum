using Atlasum.Core.Inventory;
using Atlasum.Core.Persistence;
using Microsoft.Data.Sqlite;

namespace Atlasum.Infrastructure.Persistence;

/// <summary>
/// Stores inventory sessions in a local SQLite database.
/// </summary>
public sealed class SqliteScanSessionRepository :
    IIncrementalScanSessionRepository,
    IScanFileQueryRepository
{
    private readonly Dictionary<(Guid ScanId, MediaKind Kind), long> _mediaCountCache = [];
    private readonly object _mediaCountCacheLock = new();
    private const string EffectiveFilesCte = """
        WITH RECURSIVE
        scan_lineage(scan_id, base_scan_id, depth) AS (
            SELECT id, base_scan_id, 0
            FROM scan_sessions
            WHERE id = $effectiveScanId AND is_completed = 1
            UNION ALL
            SELECT parent.id, parent.base_scan_id, lineage.depth + 1
            FROM scan_lineage AS lineage
            JOIN scan_sessions AS parent ON parent.id = lineage.base_scan_id
            WHERE parent.is_completed = 1
        ),
        ranked_file_changes AS (
            SELECT files.*,
                   ROW_NUMBER() OVER (
                PARTITION BY files.relative_path
                       ORDER BY lineage.depth
                   ) AS change_rank
            FROM scan_lineage AS lineage
            JOIN scan_files AS files ON files.scan_id = lineage.scan_id
        ),
        effective_files AS (
            SELECT relative_path, name, extension, size_bytes,
                   created_time_utc, last_write_time_utc,
                   last_access_time_utc, attributes
            FROM ranked_file_changes
            WHERE change_rank = 1 AND is_deleted = 0
        )
        """;

    private readonly string _connectionString;

    /// <summary>
    /// Initializes the local database schema when it does not yet exist.
    /// </summary>
    public SqliteScanSessionRepository(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        SqliteProviderBootstrap.EnsureInitialized();

        var fullDatabasePath = Path.GetFullPath(databasePath);
        SqliteDatabaseInitializer.Ensure(fullDatabasePath);

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = fullDatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            ForeignKeys = true,
            Pooling = false
        }.ToString();
    }

    /// <inheritdoc />
    public void Save(ScanSession session)
    {
        ArgumentNullException.ThrowIfNull(session);

        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();
        var baseScanId = FindLatestCompletedScan(
            connection,
            transaction,
            session.RootPath,
            session.StorageVolumeId);

        InsertSession(connection, transaction, session, baseScanId);

        foreach (var file in session.Files)
        {
            InsertFile(connection, transaction, session.Id, file);
        }

        foreach (var error in session.Errors)
        {
            InsertError(connection, transaction, session.Id, error);
        }

        if (baseScanId is Guid previousScanId)
        {
            InsertRemovedFiles(connection, transaction, session.Id, previousScanId);
            DeleteUnchangedFiles(connection, transaction, session.Id, previousScanId);
        }

        transaction.Commit();
        lock (_mediaCountCacheLock)
        {
            _mediaCountCache.Clear();
        }
    }

    /// <inheritdoc />
    public IIncrementalScanSessionWriter Begin(
        string rootPath,
        DateTime startedAtUtc,
        long? storageVolumeId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);

        var scanId = Guid.NewGuid();
        var normalizedRootPath = Path.GetFullPath(rootPath);
        var normalizedStartedAtUtc = startedAtUtc.ToUniversalTime();

        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();
        InsertIncompleteSession(
            connection,
            transaction,
            scanId,
            normalizedRootPath,
            normalizedStartedAtUtc,
            storageVolumeId,
            null);
        transaction.Commit();

        return new IncrementalScanSessionWriter(
            _connectionString,
            scanId,
            normalizedRootPath,
            storageVolumeId,
            () =>
            {
                lock (_mediaCountCacheLock)
                {
                    _mediaCountCache.Clear();
                }
            });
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
    public ScanSessionSummary? GetSummary(Guid scanId)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = EffectiveFilesCte + """
            SELECT sessions.id,
                   sessions.root_path,
                   sessions.started_at_utc,
                   sessions.completed_at_utc,
                   (SELECT COUNT(*) FROM effective_files),
                   (SELECT COALESCE(SUM(size_bytes), 0) FROM effective_files),
                   (SELECT COUNT(*) FROM scan_errors WHERE scan_id = sessions.id)
            FROM scan_sessions AS sessions
            WHERE sessions.id = $id AND sessions.is_completed = 1;
            """;
        command.Parameters.AddWithValue("$id", scanId.ToString("D"));
        command.Parameters.AddWithValue("$effectiveScanId", scanId.ToString("D"));
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadSummary(reader) : null;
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
            WITH RECURSIVE
            recent_sessions AS (
                SELECT *
                FROM scan_sessions
                WHERE is_completed = 1
                ORDER BY completed_at_utc DESC, id DESC
                LIMIT $take
            ),
            scan_lineage(session_id, scan_id, base_scan_id, depth) AS (
                SELECT id, id, base_scan_id, 0
                FROM recent_sessions
                UNION ALL
                SELECT lineage.session_id, parent.id, parent.base_scan_id,
                       lineage.depth + 1
                FROM scan_lineage AS lineage
                JOIN scan_sessions AS parent ON parent.id = lineage.base_scan_id
                WHERE parent.is_completed = 1
            ),
            ranked_file_changes AS (
                SELECT lineage.session_id, files.size_bytes, files.is_deleted,
                       ROW_NUMBER() OVER (
                           PARTITION BY lineage.session_id, files.relative_path
                           ORDER BY lineage.depth
                       ) AS change_rank
                FROM scan_lineage AS lineage
                JOIN scan_files AS files ON files.scan_id = lineage.scan_id
            ),
            file_stats AS (
                SELECT session_id, COUNT(*) AS file_count,
                       SUM(size_bytes) AS total_size_bytes
                FROM ranked_file_changes
                WHERE change_rank = 1 AND is_deleted = 0
                GROUP BY session_id
            )
            SELECT sessions.id,
                   sessions.root_path,
                   sessions.started_at_utc,
                   sessions.completed_at_utc,
                   COALESCE(stats.file_count, 0),
                   COALESCE(stats.total_size_bytes, 0),
                   (SELECT COUNT(*) FROM scan_errors WHERE scan_id = sessions.id)
            FROM recent_sessions AS sessions
            LEFT JOIN file_stats AS stats ON stats.session_id = sessions.id
            ORDER BY sessions.completed_at_utc DESC, sessions.id DESC;
            """;
        command.Parameters.AddWithValue("$take", take);

        var summaries = new List<ScanSessionSummary>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            summaries.Add(ReadSummary(reader));
        }

        return summaries;
    }

    public ScanFilePage ListFiles(Guid scanId, int skip, int take)
    {
        if (skip < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(skip));
        }
        if (take <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(take));
        }

        using var connection = OpenConnection();
        var totalCount = GetCompletedFileCount(connection, scanId);
        using var command = connection.CreateCommand();
        command.CommandText = EffectiveFilesCte + """
            SELECT relative_path, name, extension, size_bytes,
                   created_time_utc, last_write_time_utc,
                   last_access_time_utc, attributes
            FROM effective_files
            ORDER BY relative_path COLLATE NOCASE, relative_path COLLATE BINARY
            LIMIT $take OFFSET $skip;
            """;
        command.Parameters.AddWithValue("$effectiveScanId", scanId.ToString("D"));
        command.Parameters.AddWithValue("$skip", skip);
        command.Parameters.AddWithValue("$take", take);
        using var reader = command.ExecuteReader();
        var files = new List<FileRecord>();
        while (reader.Read())
        {
            files.Add(ReadFile(reader));
        }

        return new ScanFilePage(files, totalCount);
    }

    public FileRecord? GetFile(Guid scanId, string relativePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = EffectiveFilesCte + """
            SELECT relative_path, name, extension, size_bytes,
                   created_time_utc, last_write_time_utc,
                   last_access_time_utc, attributes
            FROM effective_files
            WHERE relative_path = $relativePath COLLATE NOCASE
            ORDER BY
                CASE
                    WHEN relative_path = $relativePath THEN 0
                    ELSE 1
                END,
                relative_path
            LIMIT 1;
            """;
        command.Parameters.AddWithValue("$effectiveScanId", scanId.ToString("D"));
        command.Parameters.AddWithValue("$relativePath", relativePath);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadFile(reader) : null;
    }

    public ScanMediaPage ListMediaFiles(
        Guid scanId,
        MediaKind kind,
        int skip,
        int take)
    {
        if (skip < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(skip));
        }
        if (take <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(take));
        }

        using var connection = OpenConnection();
        using var baseCommand = connection.CreateCommand();
        baseCommand.CommandText = """
            SELECT base_scan_id
            FROM scan_sessions
            WHERE id = $scanId AND is_completed = 1;
            """;
        baseCommand.Parameters.AddWithValue("$scanId", scanId.ToString("D"));
        using var baseReader = baseCommand.ExecuteReader();
        var isBaseScan = baseReader.Read()
            && baseReader.IsDBNull(0);
        baseReader.Close();

        if (isBaseScan)
        {
            var directMediaPredicate = GetMediaPredicate(kind);
            var cacheKey = (ScanId: scanId, Kind: kind);
            long directTotalCount;
            lock (_mediaCountCacheLock)
            {
                if (_mediaCountCache.TryGetValue(cacheKey, out directTotalCount))
                {
                    // Use the cached exact count for this base scan.
                }
                else
                {
                    using var directCountCommand = connection.CreateCommand();
                    directCountCommand.CommandText = $"""
                        SELECT COUNT(*)
                        FROM scan_files
                        WHERE scan_id = $scanId
                          AND is_deleted = 0
                          AND {directMediaPredicate};
                        """;
                    directCountCommand.Parameters.AddWithValue("$scanId", scanId.ToString("D"));
                    directTotalCount = Convert.ToInt64(directCountCommand.ExecuteScalar());
                    _mediaCountCache[cacheKey] = directTotalCount;
                }
            }

            using var directCommand = connection.CreateCommand();
            directCommand.CommandText = $"""
                SELECT relative_path, name, extension, size_bytes,
                       created_time_utc, last_write_time_utc,
                       last_access_time_utc, attributes
                FROM scan_files
                WHERE scan_id = $scanId
                  AND is_deleted = 0
                  AND {directMediaPredicate}
                ORDER BY last_write_time_utc DESC, relative_path COLLATE NOCASE
                LIMIT $take OFFSET $skip;
                """;
            directCommand.Parameters.AddWithValue("$scanId", scanId.ToString("D"));
            directCommand.Parameters.AddWithValue("$skip", skip);
            directCommand.Parameters.AddWithValue("$take", take);

            var directFiles = new List<FileRecord>();
            using var directReader = directCommand.ExecuteReader();
            while (directReader.Read())
            {
                directFiles.Add(ReadFile(directReader));
            }

            return new ScanMediaPage(directFiles, directTotalCount);
        }

        var mediaPredicate = GetMediaPredicate(kind);
        using var countCommand = connection.CreateCommand();
        countCommand.CommandText = EffectiveFilesCte + $"""
            SELECT COUNT(*)
            FROM effective_files
            WHERE {mediaPredicate};
            """;
        countCommand.Parameters.AddWithValue(
            "$effectiveScanId",
            scanId.ToString("D"));
        var totalCount = Convert.ToInt64(countCommand.ExecuteScalar());

        using var command = connection.CreateCommand();
        command.CommandText = EffectiveFilesCte + $"""
            SELECT relative_path, name, extension, size_bytes,
                   created_time_utc, last_write_time_utc,
                   last_access_time_utc, attributes
            FROM effective_files
            WHERE {mediaPredicate}
            ORDER BY last_write_time_utc DESC, relative_path COLLATE NOCASE
            LIMIT $take OFFSET $skip;
            """;
        command.Parameters.AddWithValue(
            "$effectiveScanId",
            scanId.ToString("D"));
        command.Parameters.AddWithValue("$skip", skip);
        command.Parameters.AddWithValue("$take", take);

        var files = new List<FileRecord>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            files.Add(ReadFile(reader));
        }

        return new ScanMediaPage(files, totalCount);
    }

    public IReadOnlyList<MediaMonthSummary> ListMediaTimeline(
        Guid scanId,
        MediaKind kind)
    {
        using var connection = OpenConnection();
        var mediaPredicate = GetMediaPredicate(kind);
        using var command = connection.CreateCommand();
        command.CommandText = EffectiveFilesCte + $"""
            SELECT substr(last_write_time_utc, 1, 7),
                   COUNT(*),
                   COALESCE(SUM(size_bytes), 0)
            FROM effective_files
            WHERE {mediaPredicate}
            GROUP BY substr(last_write_time_utc, 1, 7)
            ORDER BY substr(last_write_time_utc, 1, 7) DESC;
            """;
        command.Parameters.AddWithValue(
            "$effectiveScanId",
            scanId.ToString("D"));

        var timeline = new List<MediaMonthSummary>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            timeline.Add(new MediaMonthSummary(
                reader.GetString(0),
                reader.GetInt64(1),
                reader.GetInt64(2)));
        }
        return timeline;
    }

    private static string GetMediaPredicate(MediaKind kind)
    {
        return kind switch
        {
            MediaKind.Photo =>
                "extension COLLATE NOCASE IN ('.jpg','.jpeg','.png','.gif','.webp','.bmp','.tiff','.tif','.heic','.avif')",
            MediaKind.Video =>
                "extension COLLATE NOCASE IN ('.mp4','.mov','.mkv','.avi','.webm','.m4v','.mpeg','.mpg','.3gp')",
            MediaKind.All =>
                "extension COLLATE NOCASE IN ('.jpg','.jpeg','.png','.gif','.webp','.bmp','.tiff','.tif','.heic','.avif','.mp4','.mov','.mkv','.avi','.webm','.m4v','.mpeg','.mpg','.3gp')",
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
    }

    private ScanSession? GetById(SqliteConnection connection, Guid scanId)
    {
        using var sessionCommand = connection.CreateCommand();
        sessionCommand.CommandText = """
            SELECT root_path, started_at_utc, completed_at_utc, storage_volume_id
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
        var storageVolumeId = reader.IsDBNull(3) ? (long?)null : reader.GetInt64(3);

        reader.Close();
        return new ScanSession(
            scanId,
            rootPath,
            startedAtUtc,
            completedAtUtc,
            GetFiles(connection, scanId),
            GetErrors(connection, scanId),
            storageVolumeId);
    }

    private static IReadOnlyList<FileRecord> GetFiles(SqliteConnection connection, Guid scanId)
    {
        using var command = connection.CreateCommand();
        command.CommandText = EffectiveFilesCte + """
            SELECT relative_path, name, extension, size_bytes, created_time_utc,
                   last_write_time_utc, last_access_time_utc, attributes
            FROM effective_files
            ORDER BY relative_path COLLATE NOCASE;
            """;
        command.Parameters.AddWithValue("$effectiveScanId", scanId.ToString("D"));

        using var reader = command.ExecuteReader();
        var files = new List<FileRecord>();

        while (reader.Read())
        {
            files.Add(ReadFile(reader));
        }

        return files;
    }

    private static FileRecord ReadFile(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetInt64(3),
            DateTime.Parse(reader.GetString(4), null, System.Globalization.DateTimeStyles.RoundtripKind),
            DateTime.Parse(reader.GetString(5), null, System.Globalization.DateTimeStyles.RoundtripKind),
            DateTime.Parse(reader.GetString(6), null, System.Globalization.DateTimeStyles.RoundtripKind),
            (FileAttributes)reader.GetInt32(7));

    private static ScanSessionSummary ReadSummary(SqliteDataReader reader) =>
        new(
            Guid.Parse(reader.GetString(0)),
            reader.GetString(1),
            DateTime.Parse(reader.GetString(2), null, System.Globalization.DateTimeStyles.RoundtripKind),
            DateTime.Parse(reader.GetString(3), null, System.Globalization.DateTimeStyles.RoundtripKind),
            reader.GetInt64(4),
            reader.GetInt64(5),
            reader.GetInt64(6));

    private static long GetCompletedFileCount(
        SqliteConnection connection,
        Guid scanId)
    {
        using var command = connection.CreateCommand();
        command.CommandText = EffectiveFilesCte + """
            SELECT CASE
                WHEN EXISTS (
                    SELECT 1
                    FROM scan_sessions
                    WHERE id = $id AND is_completed = 1)
                THEN (SELECT COUNT(*) FROM effective_files)
                ELSE NULL
            END;
            """;
        command.Parameters.AddWithValue("$id", scanId.ToString("D"));
        command.Parameters.AddWithValue("$effectiveScanId", scanId.ToString("D"));
        var value = command.ExecuteScalar();
        return value is null || value == DBNull.Value
            ? throw new InvalidOperationException(
                $"Completed scan was not found: {scanId:D}")
            : Convert.ToInt64(value);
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

    private static void InsertSession(
        SqliteConnection connection,
        SqliteTransaction transaction,
        ScanSession session,
        Guid? baseScanId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO scan_sessions (
                id, root_path, started_at_utc, completed_at_utc, is_completed,
                storage_volume_id, base_scan_id)
            VALUES (
                $id, $rootPath, $startedAtUtc, $completedAtUtc, 1,
                $storageVolumeId, $baseScanId);
            """;
        command.Parameters.AddWithValue("$id", session.Id.ToString("D"));
        command.Parameters.AddWithValue("$rootPath", session.RootPath);
        command.Parameters.AddWithValue("$startedAtUtc", session.StartedAtUtc.ToString("O"));
        command.Parameters.AddWithValue("$completedAtUtc", session.CompletedAtUtc.ToString("O"));
        command.Parameters.AddWithValue(
            "$storageVolumeId",
            (object?)session.StorageVolumeId ?? DBNull.Value);
        command.Parameters.AddWithValue(
            "$baseScanId",
            baseScanId?.ToString("D") ?? (object)DBNull.Value);
        command.ExecuteNonQuery();
    }

    private static void InsertIncompleteSession(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid scanId,
        string rootPath,
        DateTime startedAtUtc,
        long? storageVolumeId,
        Guid? baseScanId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO scan_sessions (
                id, root_path, started_at_utc, completed_at_utc, is_completed,
                storage_volume_id, base_scan_id)
            VALUES (
                $id, $rootPath, $startedAtUtc, $completedAtUtc, 0,
                $storageVolumeId, $baseScanId);
            """;
        command.Parameters.AddWithValue("$id", scanId.ToString("D"));
        command.Parameters.AddWithValue("$rootPath", rootPath);
        command.Parameters.AddWithValue("$startedAtUtc", startedAtUtc.ToString("O"));
        command.Parameters.AddWithValue("$completedAtUtc", startedAtUtc.ToString("O"));
        command.Parameters.AddWithValue(
            "$storageVolumeId",
            (object?)storageVolumeId ?? DBNull.Value);
        command.Parameters.AddWithValue(
            "$baseScanId",
            baseScanId?.ToString("D") ?? (object)DBNull.Value);
        command.ExecuteNonQuery();
    }

    private static Guid? FindLatestCompletedScan(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string rootPath,
        long? storageVolumeId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            WITH RECURSIVE
            tips AS (
                SELECT id, base_scan_id, completed_at_utc
                FROM scan_sessions
                WHERE is_completed = 1
                  AND root_path = $rootPath
                  AND storage_volume_id IS $storageVolumeId
                  AND NOT EXISTS (
                      SELECT 1
                      FROM scan_sessions AS child
                      WHERE child.is_completed = 1
                        AND child.base_scan_id = scan_sessions.id)
            ),
            tip_lineage(tip_id, scan_id, base_scan_id, completed_at_utc, depth) AS (
                SELECT id, id, base_scan_id, completed_at_utc, 0
                FROM tips
                UNION ALL
                SELECT lineage.tip_id, parent.id, parent.base_scan_id,
                       parent.completed_at_utc, lineage.depth + 1
                FROM tip_lineage AS lineage
                JOIN scan_sessions AS parent ON parent.id = lineage.base_scan_id
                WHERE parent.is_completed = 1
            )
            SELECT tips.id
            FROM tips
            JOIN tip_lineage AS lineage ON lineage.tip_id = tips.id
            GROUP BY tips.id
            ORDER BY MAX(lineage.completed_at_utc) DESC,
                     MAX(lineage.depth) DESC,
                     tips.completed_at_utc DESC, tips.id DESC
            LIMIT 1;
            """;
        command.Parameters.AddWithValue("$rootPath", rootPath);
        command.Parameters.AddWithValue(
            "$storageVolumeId",
            (object?)storageVolumeId ?? DBNull.Value);
        var value = command.ExecuteScalar();
        return value is string id && Guid.TryParse(id, out var scanId)
            ? scanId
            : null;
    }

    private static void InsertRemovedFiles(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid scanId,
        Guid baseScanId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = EffectiveFilesCte + """
            INSERT INTO scan_files (
                scan_id, relative_path, name, extension, size_bytes,
                created_time_utc, last_write_time_utc,
                last_access_time_utc, attributes, is_deleted)
            SELECT
                $scanId, relative_path, name, extension, size_bytes,
                created_time_utc, last_write_time_utc,
                last_access_time_utc, attributes, 1
            FROM effective_files AS baseline
            WHERE NOT EXISTS (
                SELECT 1
                FROM scan_errors
                WHERE scan_id = $scanId)
              AND NOT EXISTS (
                SELECT 1
                FROM scan_files AS current
                WHERE current.scan_id = $scanId
                  AND current.relative_path = baseline.relative_path
                  AND current.is_deleted = 0);
            """;
        command.Parameters.AddWithValue("$effectiveScanId", baseScanId.ToString("D"));
        command.Parameters.AddWithValue("$scanId", scanId.ToString("D"));
        command.ExecuteNonQuery();
    }

    private static void DeleteUnchangedFiles(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid scanId,
        Guid baseScanId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = EffectiveFilesCte + """
            DELETE FROM scan_files
            WHERE scan_id = $scanId
              AND is_deleted = 0
              AND EXISTS (
                  SELECT 1
                  FROM effective_files AS baseline
                  WHERE baseline.relative_path =
                        scan_files.relative_path
                    AND baseline.name = scan_files.name
                    AND baseline.extension = scan_files.extension
                    AND baseline.size_bytes = scan_files.size_bytes
                    AND baseline.created_time_utc =
                        scan_files.created_time_utc
                    AND baseline.last_write_time_utc =
                        scan_files.last_write_time_utc
                    AND baseline.last_access_time_utc =
                        scan_files.last_access_time_utc
                    AND baseline.attributes = scan_files.attributes);
            """;
        command.Parameters.AddWithValue("$effectiveScanId", baseScanId.ToString("D"));
        command.Parameters.AddWithValue("$scanId", scanId.ToString("D"));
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

    private sealed class IncrementalScanSessionWriter : IIncrementalScanSessionWriter
    {
        private readonly string _connectionString;
        private readonly string _rootPath;
        private readonly long? _storageVolumeId;
        private readonly Action _mediaCountCacheInvalidator;
        private bool _completed;
        private bool _disposed;

        public IncrementalScanSessionWriter(
            string connectionString,
            Guid scanId,
            string rootPath,
            long? storageVolumeId,
            Action mediaCountCacheInvalidator)
        {
            _connectionString = connectionString;
            _rootPath = rootPath;
            _storageVolumeId = storageVolumeId;
            _mediaCountCacheInvalidator = mediaCountCacheInvalidator;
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
            using var transaction = connection.BeginTransaction();
            var latestScanId = FindLatestCompletedScan(
                connection, transaction, _rootPath, _storageVolumeId);
            if (latestScanId is Guid baseScanId)
            {
                InsertRemovedFiles(connection, transaction, ScanId, baseScanId);
                DeleteUnchangedFiles(connection, transaction, ScanId, baseScanId);
            }

            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                UPDATE scan_sessions
                SET completed_at_utc = $completedAtUtc,
                    base_scan_id = $baseScanId,
                    is_completed = 1
                WHERE id = $id AND is_completed = 0;
                """;
            command.Parameters.AddWithValue(
                "$completedAtUtc",
                completedAtUtc.ToUniversalTime().ToString("O"));
            command.Parameters.AddWithValue("$id", ScanId.ToString("D"));
            command.Parameters.AddWithValue(
                "$baseScanId", latestScanId?.ToString("D") ?? (object)DBNull.Value);

            if (command.ExecuteNonQuery() != 1)
            {
                transaction.Rollback();
                throw new InvalidOperationException(
                    "The incremental scan session no longer exists or is already complete.");
            }

            transaction.Commit();
            _completed = true;
            _mediaCountCacheInvalidator();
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