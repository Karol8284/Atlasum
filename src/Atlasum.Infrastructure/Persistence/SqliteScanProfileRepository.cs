using System.Text.Json;
using Atlasum.Core.ScanProfiles;
using Microsoft.Data.Sqlite;

namespace Atlasum.Infrastructure.Persistence;

/// <summary>
/// Stores named scan profiles in the local Atlasum SQLite database.
/// </summary>
public sealed class SqliteScanProfileRepository : IScanProfileRepository
{
    private readonly string _connectionString;

    /// <summary>
    /// Initializes the scan-profile schema in the selected local database.
    /// </summary>
    public SqliteScanProfileRepository(string databasePath)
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
    public void Save(ScanProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);

        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO scan_profiles (
                id, name, root_path, include_hidden_and_system_files, follow_reparse_points,
                maximum_depth, excluded_directory_paths_json, updated_at_utc)
            VALUES (
                $id, $name, $rootPath, $includeHiddenAndSystemFiles, $followReparsePoints,
                $maximumDepth, $excludedDirectoryPathsJson, $updatedAtUtc)
            ON CONFLICT(name) DO UPDATE SET
                id = excluded.id,
                root_path = excluded.root_path,
                include_hidden_and_system_files = excluded.include_hidden_and_system_files,
                follow_reparse_points = excluded.follow_reparse_points,
                maximum_depth = excluded.maximum_depth,
                excluded_directory_paths_json = excluded.excluded_directory_paths_json,
                updated_at_utc = excluded.updated_at_utc;
            """;
        command.Parameters.AddWithValue("$id", profile.Id.ToString("D"));
        command.Parameters.AddWithValue("$name", profile.Name);
        command.Parameters.AddWithValue("$rootPath", profile.RootPath);
        command.Parameters.AddWithValue("$includeHiddenAndSystemFiles", profile.IncludeHiddenAndSystemFiles ? 1 : 0);
        command.Parameters.AddWithValue("$followReparsePoints", profile.FollowReparsePoints ? 1 : 0);
        command.Parameters.AddWithValue("$maximumDepth", (object?)profile.MaximumDepth ?? DBNull.Value);
        command.Parameters.AddWithValue("$excludedDirectoryPathsJson", JsonSerializer.Serialize(profile.ExcludedDirectoryPaths));
        command.Parameters.AddWithValue("$updatedAtUtc", profile.UpdatedAtUtc.ToString("O"));
        command.ExecuteNonQuery();
    }

    /// <inheritdoc />
    public ScanProfile? GetByName(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, name, root_path, include_hidden_and_system_files, follow_reparse_points,
                   maximum_depth, excluded_directory_paths_json, updated_at_utc
            FROM scan_profiles
            WHERE name = $name COLLATE NOCASE;
            """;
        command.Parameters.AddWithValue("$name", name);

        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadProfile(reader) : null;
    }

    /// <inheritdoc />
    public IReadOnlyList<ScanProfile> List()
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, name, root_path, include_hidden_and_system_files, follow_reparse_points,
                   maximum_depth, excluded_directory_paths_json, updated_at_utc
            FROM scan_profiles
            ORDER BY name COLLATE NOCASE;
            """;

        using var reader = command.ExecuteReader();
        var profiles = new List<ScanProfile>();
        while (reader.Read())
        {
            profiles.Add(ReadProfile(reader));
        }

        return profiles;
    }

    private static ScanProfile ReadProfile(SqliteDataReader reader)
    {
        var excludedDirectories = JsonSerializer.Deserialize<string[]>(reader.GetString(6)) ?? [];
        return new ScanProfile(
            Guid.Parse(reader.GetString(0)),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetInt32(3) != 0,
            reader.GetInt32(4) != 0,
            reader.IsDBNull(5) ? null : reader.GetInt32(5),
            excludedDirectories,
            DateTime.Parse(reader.GetString(7), null, System.Globalization.DateTimeStyles.RoundtripKind));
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
            """;
        command.ExecuteNonQuery();
        SqliteSchemaMetadata.StampWhenComplete(connection, transaction);
        transaction.Commit();
    }
}