using System.Text;

namespace Atlasum.Vault;

/// <summary>
/// Validates and normalizes encrypted logical paths stored inside a Vault project snapshot.
/// </summary>
public static class LogicalPathValidator
{
    public const int MaximumLogicalPathBytes = 512;

    /// <summary>
    /// Normalizes a relative logical path and rejects path traversal or absolute paths.
    /// </summary>
    public static string Normalize(string rawPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rawPath);
        if (rawPath.Contains('\0') || rawPath.Any(char.IsControl))
        {
            throw new ArgumentException("Logical paths cannot contain null or control characters.", nameof(rawPath));
        }

        var normalized = rawPath.Replace('\\', '/').Trim();
        if (normalized.StartsWith('/') || normalized.Contains(':'))
        {
            throw new ArgumentException("Logical paths must be relative and cannot contain drive letters.", nameof(rawPath));
        }

        var segments = normalized.Split('/', StringSplitOptions.None);
        var cleanSegments = new List<string>(segments.Length);
        foreach (var segment in segments)
        {
            if (string.IsNullOrEmpty(segment) || segment is "." or "..")
            {
                throw new ArgumentException(
                    $"Logical path contains an invalid segment: '{rawPath}'.",
                    nameof(rawPath));
            }

            cleanSegments.Add(segment);
        }

        var result = string.Join('/', cleanSegments);
        if (Encoding.UTF8.GetByteCount(result) > MaximumLogicalPathBytes)
        {
            throw new ArgumentException(
                $"Logical path exceeds the {MaximumLogicalPathBytes}-byte UTF-8 limit.",
                nameof(rawPath));
        }

        return result;
    }

    /// <summary>
    /// Normalizes a target Vault prefix (for example, "projects/private-space").
    /// </summary>
    public static string NormalizePrefix(string prefix)
    {
        var trimmed = prefix.Replace('\\', '/').Trim().Trim('/');
        return Normalize(trimmed);
    }

    /// <summary>
    /// Safely combines a validated Vault prefix with a validated relative path.
    /// </summary>
    public static string Combine(string prefix, string relativePath)
    {
        var normalizedPrefix = NormalizePrefix(prefix);
        var normalizedRelative = Normalize(relativePath);
        return Normalize($"{normalizedPrefix}/{normalizedRelative}");
    }

    /// <summary>
    /// Resolves a logical path inside a destination directory and blocks directory escapes.
    /// </summary>
    public static string ResolveSafeDestination(string destinationRoot, string logicalPath)
    {
        var rootFull = Path.GetFullPath(destinationRoot);
        var rootWithSeparator = rootFull.EndsWith(Path.DirectorySeparatorChar)
            ? rootFull
            : rootFull + Path.DirectorySeparatorChar;
        var normalized = Normalize(logicalPath);
        var combined = Path.GetFullPath(Path.Combine(rootFull, normalized.Replace('/', Path.DirectorySeparatorChar)));
        if (!combined.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException($"Logical path escapes destination directory: '{logicalPath}'.", nameof(logicalPath));
        }

        return combined;
    }
}

/// <summary>
/// Configuration mapping a local read-only project folder to a target logical prefix in a Vault.
/// </summary>
public sealed record ProjectBackupMapping(
    Guid MappingId,
    string Name,
    string SourceFolderPath,
    string TargetVaultPrefix,
    IReadOnlyList<string> ExclusionPatterns,
    long MaxFileSizeBytes = ProjectBackupMapping.DefaultMaxFileSizeBytes,
    bool AutoBackupEnabled = false,
    int DebounceSeconds = ProjectBackupMapping.DefaultDebounceSeconds,
    int RetentionCount = ProjectBackupMapping.DefaultRetentionCount)
{
    public const long DefaultMaxFileSizeBytes = 16L * 1024 * 1024;
    public const int DefaultDebounceSeconds = 20;
    public const int DefaultRetentionCount = 10;

    public static readonly IReadOnlyList<string> DefaultExclusions =
    [
        ".venv",
        "bin",
        "obj",
        "node_modules",
        "__pycache__",
        ".git/index.lock",
        "*.tmp",
        "~$*",
        "*.part",
        ".crdownload"
    ];

    /// <summary>
    /// Validates mapping invariants before persisting or executing a backup.
    /// </summary>
    public void Validate()
    {
        if (MappingId == Guid.Empty)
        {
            throw new ArgumentException("MappingId cannot be empty.", nameof(MappingId));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(Name);
        ArgumentException.ThrowIfNullOrWhiteSpace(SourceFolderPath);
        _ = LogicalPathValidator.NormalizePrefix(TargetVaultPrefix);
        if (MaxFileSizeBytes <= 0 || MaxFileSizeBytes > 64L * 1024 * 1024)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxFileSizeBytes));
        }

        if (DebounceSeconds is < 1 or > 3600)
        {
            throw new ArgumentOutOfRangeException(nameof(DebounceSeconds));
        }

        if (RetentionCount is < 1 or > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(RetentionCount));
        }
    }
}

/// <summary>
/// Authenticated metadata describing one file inside a Vault project backup snapshot.
/// </summary>
public sealed record ProjectFileRecord(
    Guid Id,
    string OpaquePath,
    string LogicalPath,
    long Length,
    string ContentHash,
    DateTimeOffset LastWriteTimeUtc,
    ulong Generation);

/// <summary>
/// Describes one retained project snapshot generation for history and rollback.
/// </summary>
public sealed record ProjectSnapshotGeneration(
    ulong Generation,
    Guid MappingId,
    string TargetVaultPrefix,
    DateTimeOffset CreatedAtUtc,
    IReadOnlyList<ProjectFileRecord> Files)
{
    public IReadOnlyList<string> Directories { get; init; } = [];
}

/// <summary>
/// Encrypted manifest stored inside a Vault payload preserving backwards compatibility.
/// </summary>
public sealed class ProjectBackupManifest
{
    public const string EntryName = "__atlasum_project_manifest_v1";

    public int Version { get; set; } = 2;
    public List<ProjectBackupMapping> Mappings { get; set; } = [];
    public List<ProjectFileRecord> Files { get; set; } = [];
    public List<string> Directories { get; set; } = [];
    public List<ProjectSnapshotGeneration> History { get; set; } = [];
    public List<Guid> RetentionCleanupHeldMappingIds { get; set; } = [];
}

/// <summary>
/// Summarizes an incremental folder backup operation.
/// </summary>
public sealed record ProjectSnapshotReport(
    Guid MappingId,
    string TargetVaultPrefix,
    ulong Generation,
    int AddedCount,
    int UpdatedCount,
    int UnchangedCount,
    int RemovedCount,
    int ExcludedCount,
    IReadOnlyList<string> Errors,
    int RetainedCount = 0)
{
    public IReadOnlyList<string> SkippedLinks { get; init; } = [];
}

/// <summary>
/// Summarizes a verified restore operation.
/// </summary>
public sealed record ProjectRestoreReport(
    string TargetVaultPrefix,
    string DestinationDirectory,
    int RestoredCount,
    int SkippedCount,
    IReadOnlyList<string> Errors);
