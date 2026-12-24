using Atlasum.Core.Operations;
using Microsoft.Data.Sqlite;

namespace Atlasum.Infrastructure.Persistence;

/// <summary>
/// Stores approved and executed workspace operation plans in the local Atlasum database.
/// </summary>
public sealed class SqliteOperationPlanRepository : IOperationPlanRepository
{
    private readonly string _connectionString;

    /// <summary>
    /// Initializes the operation-plan schema in the selected local database.
    /// </summary>
    public SqliteOperationPlanRepository(string databasePath)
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
    public void Save(WorkspaceOperationPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);

        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO operation_plans (
                id, operation_type, scope_root_path, source_path, destination_path,
                expected_source_exists, expected_source_is_directory, expected_source_size_bytes,
                expected_source_last_write_time_utc, expected_source_attributes,
                reason, created_at_utc, status)
            VALUES (
                $id, $operationType, $scopeRootPath, $sourcePath, $destinationPath,
                $expectedSourceExists, $expectedSourceIsDirectory, $expectedSourceSizeBytes,
                $expectedSourceLastWriteTimeUtc, $expectedSourceAttributes,
                $reason, $createdAtUtc, $status)
            ON CONFLICT(id) DO UPDATE SET
                operation_type = excluded.operation_type,
                scope_root_path = excluded.scope_root_path,
                source_path = excluded.source_path,
                destination_path = excluded.destination_path,
                expected_source_exists = excluded.expected_source_exists,
                expected_source_is_directory = excluded.expected_source_is_directory,
                expected_source_size_bytes = excluded.expected_source_size_bytes,
                expected_source_last_write_time_utc = excluded.expected_source_last_write_time_utc,
                expected_source_attributes = excluded.expected_source_attributes,
                reason = excluded.reason,
                created_at_utc = excluded.created_at_utc,
                status = excluded.status;
            """;
        command.Parameters.AddWithValue("$id", plan.Id.ToString("D"));
        command.Parameters.AddWithValue("$operationType", (int)plan.Type);
        command.Parameters.AddWithValue("$scopeRootPath", plan.ScopeRootPath);
        command.Parameters.AddWithValue("$sourcePath", (object?)plan.SourcePath ?? DBNull.Value);
        command.Parameters.AddWithValue("$destinationPath", (object?)plan.DestinationPath ?? DBNull.Value);
        command.Parameters.AddWithValue("$expectedSourceExists", plan.ExpectedSourceState is null ? DBNull.Value : plan.ExpectedSourceState.Exists ? 1 : 0);
        command.Parameters.AddWithValue("$expectedSourceIsDirectory", plan.ExpectedSourceState is null ? DBNull.Value : plan.ExpectedSourceState.IsDirectory ? 1 : 0);
        command.Parameters.AddWithValue("$expectedSourceSizeBytes", (object?)plan.ExpectedSourceState?.SizeBytes ?? DBNull.Value);
        command.Parameters.AddWithValue("$expectedSourceLastWriteTimeUtc", plan.ExpectedSourceState?.LastWriteTimeUtc is DateTime time ? time.ToString("O") : DBNull.Value);
        command.Parameters.AddWithValue("$expectedSourceAttributes", plan.ExpectedSourceState?.Attributes is FileAttributes attributes ? (int)attributes : DBNull.Value);
        command.Parameters.AddWithValue("$reason", (object?)plan.Reason ?? DBNull.Value);
        command.Parameters.AddWithValue("$createdAtUtc", plan.CreatedAtUtc.ToString("O"));
        command.Parameters.AddWithValue("$status", (int)plan.Status);
        command.ExecuteNonQuery();
    }

    /// <inheritdoc />
    public WorkspaceOperationPlan? Get(Guid planId)
    {
        using var connection = OpenConnection();
        return GetPlan(connection, planId);
    }

    /// <inheritdoc />
    public IReadOnlyList<WorkspaceOperationPlan> ListRecent(int take)
    {
        if (take <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(take));
        }

        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id
            FROM operation_plans
            ORDER BY created_at_utc DESC, id DESC
            LIMIT $take;
            """;
        command.Parameters.AddWithValue("$take", take);

        using var reader = command.ExecuteReader();
        var planIds = new List<Guid>();

        while (reader.Read())
        {
            planIds.Add(Guid.Parse(reader.GetString(0)));
        }

        return planIds
            .Select(planId => GetPlan(connection, planId))
            .OfType<WorkspaceOperationPlan>()
            .ToArray();
    }

    /// <inheritdoc />
    public void AddJournalEntry(OperationJournalEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO operation_journal (plan_id, occurred_at_utc, event_type, message)
            VALUES ($planId, $occurredAtUtc, $eventType, $message);
            """;
        command.Parameters.AddWithValue("$planId", entry.PlanId.ToString("D"));
        command.Parameters.AddWithValue("$occurredAtUtc", entry.OccurredAtUtc.ToString("O"));
        command.Parameters.AddWithValue("$eventType", entry.EventType);
        command.Parameters.AddWithValue("$message", entry.Message);
        command.ExecuteNonQuery();
    }

    /// <inheritdoc />
    public IReadOnlyList<OperationJournalEntry> GetJournal(Guid planId)
    {
        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT occurred_at_utc, event_type, message
            FROM operation_journal
            WHERE plan_id = $planId
            ORDER BY id;
            """;
        command.Parameters.AddWithValue("$planId", planId.ToString("D"));

        using var reader = command.ExecuteReader();
        var entries = new List<OperationJournalEntry>();

        while (reader.Read())
        {
            entries.Add(new OperationJournalEntry(
                planId,
                DateTime.Parse(reader.GetString(0), null, System.Globalization.DateTimeStyles.RoundtripKind),
                reader.GetString(1),
                reader.GetString(2)));
        }

        return entries;
    }

    private WorkspaceOperationPlan? GetPlan(SqliteConnection connection, Guid planId)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT
                operation_type, scope_root_path, source_path, destination_path,
                expected_source_exists, expected_source_is_directory, expected_source_size_bytes,
                expected_source_last_write_time_utc, expected_source_attributes,
                reason, created_at_utc, status
            FROM operation_plans
            WHERE id = $id;
            """;
        command.Parameters.AddWithValue("$id", planId.ToString("D"));

        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        return new WorkspaceOperationPlan(
            planId,
            (WorkspaceOperationType)reader.GetInt32(0),
            reader.GetString(1),
            reader.IsDBNull(2) ? null : reader.GetString(2),
            reader.IsDBNull(3) ? null : reader.GetString(3),
            ReadPathState(reader),
            reader.IsDBNull(9) ? null : reader.GetString(9),
            DateTime.Parse(reader.GetString(10), null, System.Globalization.DateTimeStyles.RoundtripKind),
            (OperationPlanStatus)reader.GetInt32(11));
    }

    private static PathState? ReadPathState(SqliteDataReader reader)
    {
        if (reader.IsDBNull(4))
        {
            return null;
        }

        return new PathState(
            reader.GetInt32(4) != 0,
            reader.GetInt32(5) != 0,
            reader.IsDBNull(6) ? null : reader.GetInt64(6),
            reader.IsDBNull(7) ? null : DateTime.Parse(reader.GetString(7), null, System.Globalization.DateTimeStyles.RoundtripKind),
            reader.IsDBNull(8) ? null : (FileAttributes)reader.GetInt32(8));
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

            CREATE INDEX IF NOT EXISTS ix_operation_plans_created_at
                ON operation_plans (created_at_utc DESC);
            CREATE INDEX IF NOT EXISTS ix_operation_journal_plan_id
                ON operation_journal (plan_id, id);
            """;
        command.ExecuteNonQuery();
        SqliteSchemaMetadata.StampWhenComplete(connection, transaction);
        transaction.Commit();
    }
}