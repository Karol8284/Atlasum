using System.Text.Json;
using Atlasum.Vault;

namespace Atlasum.Infrastructure.Vault;

internal static class ProjectBackupManifestCodec
{
    private const int CurrentVersion = 2;
    private static readonly JsonSerializerOptions s_jsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false
    };

    public static ProjectBackupManifest Deserialize(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);

        using var json = JsonDocument.Parse(bytes);
        if (!json.RootElement.TryGetProperty("version", out var versionElement) ||
            !versionElement.TryGetInt32(out var version))
        {
            throw new VaultCorruptedException("The project backup manifest has no supported version.");
        }

        if (version > CurrentVersion)
        {
            throw new VaultCorruptedException("The project backup manifest was created by a newer version of Atlasum.");
        }

        if (version == 1)
        {
            return JsonSerializer.Deserialize<ProjectBackupManifest>(bytes, s_jsonOptions)
                ?? throw new VaultCorruptedException("The project backup manifest is empty.");
        }

        if (version != CurrentVersion)
        {
            throw new VaultCorruptedException($"Unsupported project backup manifest version: {version}.");
        }

        var document = JsonSerializer.Deserialize<ManifestV2Document>(bytes, s_jsonOptions)
            ?? throw new VaultCorruptedException("The project backup manifest is empty.");
        var records = document.Records
            ?? throw new VaultCorruptedException("The project backup manifest has no file record table.");
        var history = document.History
            ?? throw new VaultCorruptedException("The project backup manifest has no history table.");

        return new ProjectBackupManifest
        {
            Version = CurrentVersion,
            Mappings = document.Mappings
                ?? throw new VaultCorruptedException("The project backup manifest has no mapping table."),
            Files = ResolveIndexes(
                document.Files
                    ?? throw new VaultCorruptedException("The project backup manifest has no current file index."),
                records),
            Directories = document.Directories
                ?? throw new VaultCorruptedException("The project backup manifest has no directory index."),
            History = history.Select(item => new ProjectSnapshotGeneration(
                item.Generation,
                item.MappingId,
                item.TargetVaultPrefix,
                item.CreatedAtUtc,
                ResolveIndexes(
                    item.Files
                        ?? throw new VaultCorruptedException("A project backup generation has no file index."),
                    records))
            {
                Directories = item.Directories
                    ?? throw new VaultCorruptedException("A project backup generation has no directory index.")
            }).ToList(),
            RetentionCleanupHeldMappingIds = document.RetentionCleanupHeldMappingIds?.Distinct().ToList() ?? []
        };
    }

    public static byte[] Serialize(ProjectBackupManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);

        var records = new List<ProjectFileRecord>();
        var recordIndexes = new Dictionary<ProjectFileRecord, int>();

        int GetIndex(ProjectFileRecord record)
        {
            if (recordIndexes.TryGetValue(record, out var existingIndex))
            {
                return existingIndex;
            }

            var index = records.Count;
            records.Add(record);
            recordIndexes.Add(record, index);
            return index;
        }

        List<int> GetIndexes(IEnumerable<ProjectFileRecord> source) =>
            source.Select(GetIndex).ToList();

        var document = new ManifestV2Document
        {
            Version = CurrentVersion,
            Mappings = manifest.Mappings,
            Records = records,
            Files = GetIndexes(manifest.Files),
            Directories = manifest.Directories.ToList(),
            History = manifest.History.Select(item => new SnapshotIndexDocument
            {
                Generation = item.Generation,
                MappingId = item.MappingId,
                TargetVaultPrefix = item.TargetVaultPrefix,
                CreatedAtUtc = item.CreatedAtUtc,
                Files = GetIndexes(item.Files),
                Directories = item.Directories.ToList()
            }).ToList(),
            RetentionCleanupHeldMappingIds = manifest.RetentionCleanupHeldMappingIds
                .Distinct()
                .ToList()
        };

        return JsonSerializer.SerializeToUtf8Bytes(document, s_jsonOptions);
    }

    private static List<ProjectFileRecord> ResolveIndexes(
        IReadOnlyList<int> indexes,
        IReadOnlyList<ProjectFileRecord> records)
    {
        var resolved = new List<ProjectFileRecord>(indexes.Count);
        foreach (var index in indexes)
        {
            if (index < 0 || index >= records.Count)
            {
                throw new VaultCorruptedException("The project backup manifest contains an invalid file record index.");
            }

            resolved.Add(records[index]);
        }

        return resolved;
    }

    private sealed class ManifestV2Document
    {
        public ManifestV2Document()
        {
        }

        public int Version { get; set; }
        public List<ProjectBackupMapping>? Mappings { get; set; } = [];
        public List<ProjectFileRecord>? Records { get; set; } = [];
        public List<int>? Files { get; set; } = [];
        public List<string>? Directories { get; set; } = [];
        public List<SnapshotIndexDocument>? History { get; set; } = [];
        public List<Guid>? RetentionCleanupHeldMappingIds { get; set; } = [];
    }

    private sealed class SnapshotIndexDocument
    {
        public SnapshotIndexDocument()
        {
        }

        public ulong Generation { get; set; }
        public Guid MappingId { get; set; }
        public string TargetVaultPrefix { get; set; } = string.Empty;
        public DateTimeOffset CreatedAtUtc { get; set; }
        public List<int>? Files { get; set; } = [];
        public List<string>? Directories { get; set; } = [];
    }
}
