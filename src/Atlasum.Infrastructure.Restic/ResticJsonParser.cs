using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Atlasum.Application.Backup;

namespace Atlasum.Infrastructure.Restic;

internal static class ResticJsonParser
{
    public static bool TryParseBackupRunningProgress(
        Guid operationId,
        string repositoryId,
        string line,
        [NotNullWhen(true)] out BackupProgress? progress)
    {
        progress = null;
        if (!TryParseObject(line, out var document))
        {
            return false;
        }

        using (document)
        {
            if (GetOptionalString(document.RootElement, "message_type") != "status")
            {
                return false;
            }

            progress = new BackupProgress(
                operationId,
                repositoryId,
                BackupProgressState.Running,
                BackupProgressDirection.Upload,
                GetInt64(document.RootElement, "total_files"),
                GetInt64(document.RootElement, "files_done"),
                GetInt64(document.RootElement, "total_bytes"),
                GetInt64(document.RootElement, "bytes_done"),
                GetStringArray(document.RootElement, "current_files"));
            return true;
        }
    }

    public static BackupProgress ParseBackupSummary(
        Guid operationId,
        string repositoryId,
        BackupOperationResult result,
        IReadOnlyList<string> stdout)
    {
        var totalFiles = 0L;
        var totalBytes = 0L;
        foreach (var line in stdout)
        {
            if (!TryParseObject(line, out var document))
            {
                continue;
            }

            using (document)
            {
                if (GetOptionalString(document.RootElement, "message_type") != "summary")
                {
                    continue;
                }

                totalFiles = GetInt64(document.RootElement, "total_files_processed");
                totalBytes = GetInt64(document.RootElement, "total_bytes_processed");
                break;
            }
        }

        return new BackupProgress(
            operationId,
            repositoryId,
            result.State switch
            {
                BackupOperationState.Complete => BackupProgressState.Complete,
                BackupOperationState.Incomplete => BackupProgressState.Incomplete,
                BackupOperationState.Cancelled => BackupProgressState.Cancelled,
                _ => BackupProgressState.Failed
            },
            BackupProgressDirection.Upload,
            totalFiles,
            totalFiles,
            totalBytes,
            totalBytes,
            SnapshotId: result.SnapshotId);
    }

    public static bool TryParseRestoreRunningProgress(
        Guid operationId,
        string repositoryId,
        string line,
        [NotNullWhen(true)] out BackupProgress? progress)
    {
        progress = null;
        if (!TryParseObject(line, out var document))
        {
            return false;
        }

        using (document)
        {
            if (GetOptionalString(document.RootElement, "message_type") != "status")
            {
                return false;
            }

            progress = new BackupProgress(
                operationId,
                repositoryId,
                BackupProgressState.Running,
                BackupProgressDirection.Download,
                GetInt64(document.RootElement, "total_files"),
                GetInt64(document.RootElement, "files_restored"),
                GetInt64(document.RootElement, "total_bytes"),
                GetInt64(document.RootElement, "bytes_restored"));
            return true;
        }
    }

    public static BackupProgress ParseRestoreSummary(
        Guid operationId,
        string repositoryId,
        BackupOperationResult result,
        IReadOnlyList<string> stdout)
    {
        var totalFiles = 0L;
        var filesDone = 0L;
        var totalBytes = 0L;
        var bytesDone = 0L;
        foreach (var line in stdout)
        {
            if (!TryParseObject(line, out var document))
            {
                continue;
            }

            using (document)
            {
                if (GetOptionalString(document.RootElement, "message_type") != "summary")
                {
                    continue;
                }

                totalFiles = GetInt64(document.RootElement, "total_files");
                filesDone = GetInt64(document.RootElement, "files_restored");
                totalBytes = GetInt64(document.RootElement, "total_bytes");
                bytesDone = GetInt64(document.RootElement, "bytes_restored");
                break;
            }
        }

        return new BackupProgress(
            operationId,
            repositoryId,
            result.State switch
            {
                BackupOperationState.Complete => BackupProgressState.Complete,
                BackupOperationState.Incomplete => BackupProgressState.Incomplete,
                BackupOperationState.Cancelled => BackupProgressState.Cancelled,
                _ => BackupProgressState.Failed
            },
            BackupProgressDirection.Download,
            totalFiles,
            filesDone,
            totalBytes,
            bytesDone);
    }

    public static BackupOperationResult ParseBackup(
        IReadOnlyList<string> stdout,
        IReadOnlyList<string> stderr,
        int exitCode)
    {
        var problems = ExtractProblems(stderr);
        var snapshotId = ReadSnapshotId(stdout);
        if (exitCode == 3)
        {
            return new BackupOperationResult(
                BackupOperationState.Incomplete,
                snapshotId,
                Problems: problems,
                FailureReason: BackupFailureReason.None);
        }

        if (exitCode == 130)
        {
            return new BackupOperationResult(BackupOperationState.Cancelled);
        }

        if (exitCode != 0)
        {
            return new BackupOperationResult(
                BackupOperationState.Failed,
                Problems: problems,
                FailureReason: GetFailureReason(exitCode, problems));
        }

        return string.IsNullOrWhiteSpace(snapshotId)
            ? new BackupOperationResult(
                BackupOperationState.Failed,
                Problems: problems,
                FailureReason: BackupFailureReason.Unknown)
            : new BackupOperationResult(
                BackupOperationState.Complete,
                snapshotId,
                problems);
    }

    public static BackupOperationResult ParseRestore(
        IReadOnlyList<string> stderr,
        int exitCode)
    {
        var problems = ExtractProblems(stderr);
        return exitCode switch
        {
            0 => new BackupOperationResult(BackupOperationState.Complete, Problems: problems),
            130 => new BackupOperationResult(BackupOperationState.Cancelled),
            _ => new BackupOperationResult(
                BackupOperationState.Failed,
                Problems: problems,
                FailureReason: GetFailureReason(exitCode, problems))
        };
    }

    public static IReadOnlyList<BackupSnapshot> ParseSnapshots(IReadOnlyList<string> stdout)
    {
        var json = string.Join('\n', stdout);
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new InvalidDataException("restic snapshots returned no JSON payload.");
        }

        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("restic snapshots returned a non-array JSON payload.");
        }

        var snapshots = new List<BackupSnapshot>();
        foreach (var item in document.RootElement.EnumerateArray())
        {
            if (!item.TryGetProperty("id", out var idProperty) ||
                idProperty.ValueKind != JsonValueKind.String ||
                !item.TryGetProperty("time", out var timeProperty) ||
                !timeProperty.TryGetDateTimeOffset(out var time))
            {
                continue;
            }

            snapshots.Add(new BackupSnapshot(
                idProperty.GetString()!,
                GetOptionalString(item, "short_id"),
                time,
                GetOptionalString(item, "hostname"),
                GetStringArray(item, "paths")));
        }

        return snapshots
            .OrderByDescending(snapshot => snapshot.CreatedAtUtc)
            .ToArray();
    }

    public static BackupRetentionPlan ParseRetentionPlan(IReadOnlyList<string> stdout)
    {
        var json = string.Join('\n', stdout);
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new InvalidDataException("restic forget returned no JSON payload.");
        }

        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("restic forget returned a non-array JSON payload.");
        }

        var keep = new HashSet<string>(StringComparer.Ordinal);
        var remove = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in document.RootElement.EnumerateArray())
        {
            AddSnapshotIds(group, "keep", keep);
            AddSnapshotIds(group, "remove", remove);
        }

        return new BackupRetentionPlan(
            keep.Order(StringComparer.Ordinal).ToArray(),
            remove.Order(StringComparer.Ordinal).ToArray());
    }

    public static ResticBackupChangeSummary ParseBackupChangeSummary(
        IReadOnlyList<string> stdout)
    {
        foreach (var line in stdout)
        {
            if (!TryParseObject(line, out var document))
            {
                continue;
            }

            using (document)
            {
                if (GetOptionalString(document.RootElement, "message_type") != "summary")
                {
                    continue;
                }

                return new ResticBackupChangeSummary(
                    GetInt64(document.RootElement, "files_new"),
                    GetInt64(document.RootElement, "files_changed"),
                    GetInt64(document.RootElement, "files_unmodified"),
                    GetInt64(document.RootElement, "total_files_processed"));
            }
        }

        throw new InvalidDataException(
            "restic backup returned no JSON summary for mass-change detection.");
    }

    public static ResticDiffStatistics ParseDiffStatistics(
        IReadOnlyList<string> stdout)
    {
        foreach (var line in stdout)
        {
            if (!TryParseObject(line, out var document))
            {
                continue;
            }

            using (document)
            {
                if (GetOptionalString(document.RootElement, "message_type") != "statistics")
                {
                    continue;
                }

                var changedFiles = GetInt64(document.RootElement, "changed_files");
                var addedFiles = GetInt64(
                    document.RootElement,
                    "added",
                    "files");
                var removedFiles = GetInt64(
                    document.RootElement,
                    "removed",
                    "files");
                return new ResticDiffStatistics(
                    changedFiles,
                    addedFiles,
                    removedFiles);
            }
        }

        throw new InvalidDataException(
            "restic diff returned no JSON statistics for mass-change detection.");
    }

    private static string? ReadSnapshotId(IEnumerable<string> lines)
    {
        foreach (var line in lines)
        {
            if (!TryParseObject(line, out var document))
            {
                continue;
            }

            using (document)
            {
                if (GetOptionalString(document.RootElement, "message_type") == "summary")
                {
                    var snapshotId = GetOptionalNullableString(document.RootElement, "snapshot_id");
                    if (!string.IsNullOrWhiteSpace(snapshotId))
                    {
                        return snapshotId;
                    }
                }
            }
        }

        return null;
    }

    private static string[] ExtractProblems(IEnumerable<string> lines)
    {
        var problems = new List<string>();
        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            if (!TryParseObject(line, out var document))
            {
                problems.Add(line);
                continue;
            }

            using (document)
            {
                var messageType = GetOptionalNullableString(document.RootElement, "message_type");
                if (messageType is not null && messageType is not "error" and not "warning")
                {
                    continue;
                }

                var item = GetOptionalNullableString(document.RootElement, "item");
                if (!string.IsNullOrWhiteSpace(item))
                {
                    problems.Add(item);
                }
            }
        }

        return problems.ToArray();
    }

    internal static BackupFailureReason GetFailureReason(
        int exitCode,
        IReadOnlyList<string> problems)
    {
        if (problems.Any(problem =>
                problem.Contains("wrong password", StringComparison.OrdinalIgnoreCase)))
        {
            return BackupFailureReason.WrongPassword;
        }

        if (problems.Any(problem =>
                problem.Contains("already locked", StringComparison.OrdinalIgnoreCase)))
        {
            return BackupFailureReason.RepositoryLocked;
        }

        if (problems.Any(problem =>
                problem.Contains("unable to open config file", StringComparison.OrdinalIgnoreCase) ||
                problem.Contains("repository does not exist", StringComparison.OrdinalIgnoreCase)))
        {
            return BackupFailureReason.RepositoryNotFound;
        }

        return exitCode switch
        {
            10 => BackupFailureReason.RepositoryNotFound,
            11 => BackupFailureReason.RepositoryLocked,
            12 => BackupFailureReason.WrongPassword,
            _ => BackupFailureReason.Unknown
        };
    }

    private static bool TryParseObject(
        string line,
        [NotNullWhen(true)] out JsonDocument? document)
    {
        try
        {
            document = JsonDocument.Parse(line);
            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                return true;
            }

            document.Dispose();
            document = null;
            return false;
        }
        catch (JsonException)
        {
            document = null;
            return false;
        }
    }

    private static string GetOptionalString(JsonElement element, string name) =>
        GetOptionalNullableString(element, name) ?? string.Empty;

    private static string? GetOptionalNullableString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static string[] GetStringArray(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value) ||
            value.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        return value.EnumerateArray()
            .Where(item => item.ValueKind == JsonValueKind.String)
            .Select(item => item.GetString()!)
            .ToArray();
    }

    private static long GetInt64(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.Number &&
        value.TryGetInt64(out var number)
            ? number
            : 0;

    private static long GetInt64(
        JsonElement element,
        string parentName,
        string childName) =>
        element.TryGetProperty(parentName, out var parent) &&
        parent.ValueKind == JsonValueKind.Object
            ? GetInt64(parent, childName)
            : 0;

    private static void AddSnapshotIds(
        JsonElement group,
        string propertyName,
        HashSet<string> destination)
    {
        if (!group.TryGetProperty(propertyName, out var snapshots) ||
            snapshots.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (var snapshot in snapshots.EnumerateArray())
        {
            var id = GetOptionalNullableString(snapshot, "id");
            if (!string.IsNullOrWhiteSpace(id))
            {
                destination.Add(id);
            }
        }
    }
}

internal sealed record ResticBackupChangeSummary(
    long FilesNew,
    long FilesChanged,
    long FilesUnmodified,
    long TotalFilesProcessed);

internal sealed record ResticDiffStatistics(
    long ChangedFiles,
    long AddedFiles,
    long RemovedFiles);
