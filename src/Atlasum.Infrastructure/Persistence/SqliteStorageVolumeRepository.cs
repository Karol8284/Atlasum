using Atlasum.Core.Storage;
using Microsoft.Data.Sqlite;

namespace Atlasum.Infrastructure.Persistence;

public sealed class SqliteStorageVolumeRepository : IStorageVolumeRepository
{
    private readonly string _connectionString;

    public SqliteStorageVolumeRepository(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        SqliteProviderBootstrap.EnsureInitialized();
        var fullPath = Path.GetFullPath(databasePath);
        SqliteDatabaseInitializer.Ensure(fullPath);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = fullPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ToString();
    }

    public long Register(
        StorageVolumeIdentity identity,
        DateTime observedAtUtc)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentException.ThrowIfNullOrWhiteSpace(identity.Identity);
        ArgumentException.ThrowIfNullOrWhiteSpace(identity.DisplayName);
        if (identity.TotalBytes < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(identity));
        }

        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO storage_volumes (
                volume_identity, serial_number, total_bytes, display_name,
                first_seen_at_utc, last_seen_at_utc)
            VALUES (
                $identity, $serialNumber, $totalBytes, $displayName,
                $observedAtUtc, $observedAtUtc)
            ON CONFLICT(volume_identity) DO UPDATE SET
                serial_number = excluded.serial_number,
                total_bytes = excluded.total_bytes,
                display_name = excluded.display_name,
                last_seen_at_utc = excluded.last_seen_at_utc
            RETURNING id;
            """;
        command.Parameters.AddWithValue("$identity", identity.Identity);
        command.Parameters.AddWithValue(
            "$serialNumber",
            (object?)identity.SerialNumber ?? DBNull.Value);
        command.Parameters.AddWithValue("$totalBytes", identity.TotalBytes);
        command.Parameters.AddWithValue("$displayName", identity.DisplayName);
        command.Parameters.AddWithValue(
            "$observedAtUtc",
            observedAtUtc.ToUniversalTime().ToString("O"));
        return Convert.ToInt64(command.ExecuteScalar());
    }

    public StorageVolume? Get(long id)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = SelectSql() + " WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);
        using var reader = command.ExecuteReader();
        return reader.Read() ? Read(reader) : null;
    }

    public StorageVolume? GetByIdentity(string identity)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(identity);
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = SelectSql() + " WHERE volume_identity = $identity;";
        command.Parameters.AddWithValue("$identity", identity);
        using var reader = command.ExecuteReader();
        return reader.Read() ? Read(reader) : null;
    }

    public IReadOnlyList<StorageVolume> List()
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = SelectSql() + " ORDER BY display_name COLLATE NOCASE, id;";
        using var reader = command.ExecuteReader();
        var volumes = new List<StorageVolume>();
        while (reader.Read())
        {
            volumes.Add(Read(reader));
        }

        return volumes;
    }

    private SqliteConnection OpenConnection()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }

    private static string SelectSql() => """
        SELECT id, volume_identity, serial_number, total_bytes,
               display_name, first_seen_at_utc, last_seen_at_utc
        FROM storage_volumes
        """;

    private static StorageVolume Read(SqliteDataReader reader) =>
        new(
            reader.GetInt64(0),
            reader.GetString(1),
            reader.IsDBNull(2) ? null : reader.GetString(2),
            reader.GetInt64(3),
            reader.GetString(4),
            DateTime.Parse(reader.GetString(5), null, System.Globalization.DateTimeStyles.RoundtripKind),
            DateTime.Parse(reader.GetString(6), null, System.Globalization.DateTimeStyles.RoundtripKind));
}
