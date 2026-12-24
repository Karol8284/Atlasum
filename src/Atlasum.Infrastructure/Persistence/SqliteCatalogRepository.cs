using Atlasum.Core.Catalog;
using Microsoft.Data.Sqlite;

namespace Atlasum.Infrastructure.Persistence;

/// <summary>
/// Stores user-created catalog annotations in the local Atlasum database.
/// </summary>
public sealed class SqliteCatalogRepository : ICatalogRepository, ICatalogViewRepository
{
    private readonly string _connectionString;

    /// <summary>
    /// Initializes the catalog schema in the selected local database.
    /// </summary>
    public SqliteCatalogRepository(string databasePath)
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
    public CatalogEntry? Get(string itemPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(itemPath);

        using var connection = OpenConnection();
        return GetEntry(connection, itemPath);
    }

    /// <inheritdoc />
    public void Save(CatalogEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();

        using (var entryCommand = connection.CreateCommand())
        {
            entryCommand.Transaction = transaction;
            entryCommand.CommandText = """
                INSERT INTO catalog_entries (item_path, category_path, note, updated_at_utc)
                VALUES ($itemPath, $categoryPath, $note, $updatedAtUtc)
                ON CONFLICT(item_path) DO UPDATE SET
                    category_path = excluded.category_path,
                    note = excluded.note,
                    updated_at_utc = excluded.updated_at_utc;
                """;
            entryCommand.Parameters.AddWithValue("$itemPath", entry.ItemPath);
            entryCommand.Parameters.AddWithValue("$categoryPath", (object?)entry.CategoryPath ?? DBNull.Value);
            entryCommand.Parameters.AddWithValue("$note", (object?)entry.Note ?? DBNull.Value);
            entryCommand.Parameters.AddWithValue("$updatedAtUtc", entry.UpdatedAtUtc.ToString("O"));
            entryCommand.ExecuteNonQuery();
        }

        ReplaceTags(connection, transaction, entry);
        ReplaceRelations(connection, transaction, entry);
        transaction.Commit();
    }

    /// <inheritdoc />
    public bool Delete(string itemPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(itemPath);

        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM catalog_entries WHERE item_path = $itemPath COLLATE NOCASE;";
        command.Parameters.AddWithValue("$itemPath", itemPath);
        return command.ExecuteNonQuery() == 1;
    }

    /// <inheritdoc />
    public IReadOnlyList<CatalogEntry> Search(string text, int take)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);

        return Search(new CatalogSearchFilter(Text: text), take);
    }

    /// <inheritdoc />
    public IReadOnlyList<CatalogEntry> Search(CatalogSearchFilter filter, int take)
    {
        ArgumentNullException.ThrowIfNull(filter);

        if (take <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(take));
        }

        var normalizedFilter = filter.Normalize();
        if (normalizedFilter.IsEmpty)
        {
            return [];
        }

        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT item_path
            FROM catalog_entries AS entries
            WHERE ($hasText = 0 OR entries.item_path LIKE $textPattern ESCAPE '!'
                OR COALESCE(entries.category_path, '') LIKE $textPattern ESCAPE '!'
                OR COALESCE(entries.note, '') LIKE $textPattern ESCAPE '!'
                OR EXISTS (
                    SELECT 1
                    FROM catalog_tags AS text_tags
                    WHERE text_tags.item_path = entries.item_path
                        AND text_tags.tag LIKE $textPattern ESCAPE '!')
                OR EXISTS (
                    SELECT 1
                    FROM catalog_relations AS text_relations
                    WHERE text_relations.source_item_path = entries.item_path
                        AND (text_relations.target_item_path LIKE $textPattern ESCAPE '!'
                            OR text_relations.relation_type LIKE $textPattern ESCAPE '!')))
                AND ($hasCategory = 0 OR entries.category_path = $categoryPath COLLATE NOCASE
                    OR entries.category_path LIKE $categoryPrefix ESCAPE '!')
                AND ($hasTag = 0 OR EXISTS (
                    SELECT 1
                    FROM catalog_tags AS filter_tags
                    WHERE filter_tags.item_path = entries.item_path
                        AND filter_tags.tag = $tag COLLATE NOCASE))
                AND ($hasRelationType = 0 OR EXISTS (
                    SELECT 1
                    FROM catalog_relations AS filter_relations
                    WHERE filter_relations.source_item_path = entries.item_path
                        AND filter_relations.relation_type = $relationType COLLATE NOCASE))
            ORDER BY entries.updated_at_utc DESC, entries.item_path COLLATE NOCASE
            LIMIT $take;
            """;
        command.Parameters.AddWithValue("$hasText", normalizedFilter.Text is null ? 0 : 1);
        command.Parameters.AddWithValue("$textPattern", normalizedFilter.Text is null ? string.Empty : $"%{EscapeLike(normalizedFilter.Text)}%");
        command.Parameters.AddWithValue("$hasCategory", normalizedFilter.CategoryPath is null ? 0 : 1);
        command.Parameters.AddWithValue("$categoryPath", (object?)normalizedFilter.CategoryPath ?? DBNull.Value);
        command.Parameters.AddWithValue("$categoryPrefix", normalizedFilter.CategoryPath is null ? string.Empty : $"{EscapeLike(normalizedFilter.CategoryPath)}/%");
        command.Parameters.AddWithValue("$hasTag", normalizedFilter.Tag is null ? 0 : 1);
        command.Parameters.AddWithValue("$tag", (object?)normalizedFilter.Tag ?? DBNull.Value);
        command.Parameters.AddWithValue("$hasRelationType", normalizedFilter.RelationType is null ? 0 : 1);
        command.Parameters.AddWithValue("$relationType", (object?)normalizedFilter.RelationType ?? DBNull.Value);
        command.Parameters.AddWithValue("$take", take);

        using var reader = command.ExecuteReader();
        var itemPaths = new List<string>();

        while (reader.Read())
        {
            itemPaths.Add(reader.GetString(0));
        }

        return itemPaths
            .Select(itemPath => GetEntry(connection, itemPath))
            .OfType<CatalogEntry>()
            .ToArray();
    }

    /// <inheritdoc />
    public IReadOnlyList<CatalogSavedView> List()
    {
        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT id, name, text_query, category_path, tag, relation_type, updated_at_utc
            FROM catalog_saved_views
            ORDER BY updated_at_utc DESC, name COLLATE NOCASE;
            """;

        using var reader = command.ExecuteReader();
        var views = new List<CatalogSavedView>();

        while (reader.Read())
        {
            views.Add(new CatalogSavedView(
                Guid.Parse(reader.GetString(0)),
                reader.GetString(1),
                new CatalogSearchFilter(
                    reader.IsDBNull(2) ? null : reader.GetString(2),
                    reader.IsDBNull(3) ? null : reader.GetString(3),
                    reader.IsDBNull(4) ? null : reader.GetString(4),
                    reader.IsDBNull(5) ? null : reader.GetString(5)),
                DateTime.Parse(reader.GetString(6), null, System.Globalization.DateTimeStyles.RoundtripKind)));
        }

        return views;
    }

    /// <inheritdoc />
    public void Save(CatalogSavedView view)
    {
        ArgumentNullException.ThrowIfNull(view);

        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO catalog_saved_views (
                id, name, text_query, category_path, tag, relation_type, updated_at_utc)
            VALUES (
                $id, $name, $textQuery, $categoryPath, $tag, $relationType, $updatedAtUtc)
            ON CONFLICT(id) DO UPDATE SET
                name = excluded.name,
                text_query = excluded.text_query,
                category_path = excluded.category_path,
                tag = excluded.tag,
                relation_type = excluded.relation_type,
                updated_at_utc = excluded.updated_at_utc;
            """;
        command.Parameters.AddWithValue("$id", view.Id.ToString("D"));
        command.Parameters.AddWithValue("$name", view.Name);
        command.Parameters.AddWithValue("$textQuery", (object?)view.Filter.Text ?? DBNull.Value);
        command.Parameters.AddWithValue("$categoryPath", (object?)view.Filter.CategoryPath ?? DBNull.Value);
        command.Parameters.AddWithValue("$tag", (object?)view.Filter.Tag ?? DBNull.Value);
        command.Parameters.AddWithValue("$relationType", (object?)view.Filter.RelationType ?? DBNull.Value);
        command.Parameters.AddWithValue("$updatedAtUtc", view.UpdatedAtUtc.ToString("O"));
        command.ExecuteNonQuery();
    }

    /// <inheritdoc />
    public bool Delete(Guid id)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM catalog_saved_views WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id.ToString("D"));
        return command.ExecuteNonQuery() == 1;
    }

    private CatalogEntry? GetEntry(SqliteConnection connection, string itemPath)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT category_path, note, updated_at_utc
            FROM catalog_entries
            WHERE item_path = $itemPath COLLATE NOCASE;
            """;
        command.Parameters.AddWithValue("$itemPath", itemPath);

        using var reader = command.ExecuteReader();

        if (!reader.Read())
        {
            return null;
        }

        var categoryPath = reader.IsDBNull(0) ? null : reader.GetString(0);
        var note = reader.IsDBNull(1) ? null : reader.GetString(1);
        var updatedAtUtc = DateTime.Parse(reader.GetString(2), null, System.Globalization.DateTimeStyles.RoundtripKind);

        return new CatalogEntry(
            itemPath,
            categoryPath,
            note,
            GetTags(connection, itemPath),
            GetRelations(connection, itemPath),
            updatedAtUtc);
    }

    private static IReadOnlyList<string> GetTags(SqliteConnection connection, string itemPath)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT tag
            FROM catalog_tags
            WHERE item_path = $itemPath COLLATE NOCASE
            ORDER BY tag COLLATE NOCASE;
            """;
        command.Parameters.AddWithValue("$itemPath", itemPath);

        using var reader = command.ExecuteReader();
        var tags = new List<string>();

        while (reader.Read())
        {
            tags.Add(reader.GetString(0));
        }

        return tags;
    }

    private static IReadOnlyList<CatalogRelation> GetRelations(SqliteConnection connection, string itemPath)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT target_item_path, relation_type
            FROM catalog_relations
            WHERE source_item_path = $itemPath COLLATE NOCASE
            ORDER BY relation_type COLLATE NOCASE, target_item_path COLLATE NOCASE;
            """;
        command.Parameters.AddWithValue("$itemPath", itemPath);

        using var reader = command.ExecuteReader();
        var relations = new List<CatalogRelation>();

        while (reader.Read())
        {
            relations.Add(new CatalogRelation(reader.GetString(0), reader.GetString(1)));
        }

        return relations;
    }

    private static void ReplaceTags(SqliteConnection connection, SqliteTransaction transaction, CatalogEntry entry)
    {
        using (var deleteCommand = connection.CreateCommand())
        {
            deleteCommand.Transaction = transaction;
            deleteCommand.CommandText = "DELETE FROM catalog_tags WHERE item_path = $itemPath COLLATE NOCASE;";
            deleteCommand.Parameters.AddWithValue("$itemPath", entry.ItemPath);
            deleteCommand.ExecuteNonQuery();
        }

        foreach (var tag in entry.Tags)
        {
            using var insertCommand = connection.CreateCommand();
            insertCommand.Transaction = transaction;
            insertCommand.CommandText = "INSERT INTO catalog_tags (item_path, tag) VALUES ($itemPath, $tag);";
            insertCommand.Parameters.AddWithValue("$itemPath", entry.ItemPath);
            insertCommand.Parameters.AddWithValue("$tag", tag);
            insertCommand.ExecuteNonQuery();
        }
    }

    private static void ReplaceRelations(SqliteConnection connection, SqliteTransaction transaction, CatalogEntry entry)
    {
        using (var deleteCommand = connection.CreateCommand())
        {
            deleteCommand.Transaction = transaction;
            deleteCommand.CommandText = "DELETE FROM catalog_relations WHERE source_item_path = $itemPath COLLATE NOCASE;";
            deleteCommand.Parameters.AddWithValue("$itemPath", entry.ItemPath);
            deleteCommand.ExecuteNonQuery();
        }

        foreach (var relation in entry.Relations)
        {
            using var insertCommand = connection.CreateCommand();
            insertCommand.Transaction = transaction;
            insertCommand.CommandText = """
                INSERT INTO catalog_relations (source_item_path, target_item_path, relation_type)
                VALUES ($sourceItemPath, $targetItemPath, $relationType);
                """;
            insertCommand.Parameters.AddWithValue("$sourceItemPath", entry.ItemPath);
            insertCommand.Parameters.AddWithValue("$targetItemPath", relation.TargetPath);
            insertCommand.Parameters.AddWithValue("$relationType", relation.RelationType);
            insertCommand.ExecuteNonQuery();
        }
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

            CREATE INDEX IF NOT EXISTS ix_catalog_entries_category
                ON catalog_entries (category_path COLLATE NOCASE);
            CREATE INDEX IF NOT EXISTS ix_catalog_tags_tag
                ON catalog_tags (tag COLLATE NOCASE);

            CREATE TABLE IF NOT EXISTS catalog_saved_views (
                id TEXT NOT NULL PRIMARY KEY,
                name TEXT NOT NULL COLLATE NOCASE UNIQUE,
                text_query TEXT NULL,
                category_path TEXT NULL,
                tag TEXT NULL,
                relation_type TEXT NULL,
                updated_at_utc TEXT NOT NULL
            );

            CREATE INDEX IF NOT EXISTS ix_catalog_saved_views_updated_at
                ON catalog_saved_views (updated_at_utc DESC);
            """;
        command.ExecuteNonQuery();
        SqliteSchemaMetadata.StampWhenComplete(connection, transaction);
        transaction.Commit();
    }

    private static string EscapeLike(string value)
    {
        return value
            .Replace("!", "!!", StringComparison.Ordinal)
            .Replace("%", "!%", StringComparison.Ordinal)
            .Replace("_", "!_", StringComparison.Ordinal);
    }
}