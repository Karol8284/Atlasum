using System.Text.Json;
using System.Text.Json.Serialization;
using Atlasum.Application.Backup;

namespace Atlasum.Infrastructure.Restic;

/// <summary>
/// Stores a local append-only history of worker status transitions.
/// </summary>
public sealed class ResticBackupStatusHistory
{
    private static readonly JsonSerializerOptions JsonOptions = CreateJsonOptions();
    private readonly string _path;
    private readonly List<BackupJobStatusHistoryEntry> _entries = [];
    private readonly object _sync = new();

    public ResticBackupStatusHistory(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(_path)
            ?? throw new ArgumentException(
                "The status history path must include a parent directory.",
                nameof(path));
        Directory.CreateDirectory(directory);
        Load();
    }

    public IReadOnlyList<BackupJobStatusHistoryEntry> GetEntries(int maximumPerJob = 100)
    {
        if (maximumPerJob <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumPerJob));
        }

        lock (_sync)
        {
            return _entries
                .Select((entry, index) => (entry, index))
                .GroupBy(item => item.entry.Status.JobId)
                .SelectMany(group => group
                    .OrderByDescending(item => item.entry.RecordedAtUtc)
                    .ThenByDescending(item => item.index)
                    .Take(maximumPerJob))
                .OrderByDescending(item => item.entry.RecordedAtUtc)
                .ThenByDescending(item => item.index)
                .Select(item => item.entry)
                .ToArray();
        }
    }

    public BackupJobStatus? GetLatest(Guid jobId)
    {
        lock (_sync)
        {
            return _entries
                .Where(entry => entry.Status.JobId == jobId)
                .Select(entry => entry.Status)
                .LastOrDefault();
        }
    }

    public void Append(
        BackupJobStatus status,
        DateTimeOffset recordedAtUtc)
    {
        ArgumentNullException.ThrowIfNull(status);
        var entry = new BackupJobStatusHistoryEntry(recordedAtUtc, status);
        lock (_sync)
        {
            using var stream = new FileStream(
                _path,
                FileMode.Append,
                FileAccess.Write,
                FileShare.Read,
                4096,
                FileOptions.WriteThrough);
            using var writer = new StreamWriter(stream, leaveOpen: true)
            {
                AutoFlush = true
            };
            writer.WriteLine(JsonSerializer.Serialize(entry, JsonOptions));
            _entries.Add(entry);
        }
    }

    private void Load()
    {
        if (!File.Exists(_path))
        {
            return;
        }

        var lineNumber = 0;
        foreach (var line in File.ReadLines(_path))
        {
            lineNumber++;
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            try
            {
                var entry = JsonSerializer.Deserialize<BackupJobStatusHistoryEntry>(
                    line,
                    JsonOptions);
                if (entry is null)
                {
                    throw new InvalidDataException("The status history entry is null.");
                }
                if (entry.RecordedAtUtc == default ||
                    entry.Status is null ||
                    entry.Status.JobId == Guid.Empty)
                {
                    throw new InvalidDataException(
                        "The status history entry is missing required identity or timestamp fields.");
                }

                _entries.Add(entry);
            }
            catch (Exception exception) when (
                exception is JsonException or InvalidDataException or NotSupportedException)
            {
                throw new InvalidDataException(
                    $"Backup status history line {lineNumber} is invalid: {_path}",
                    exception);
            }
        }
    }

    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            RespectRequiredConstructorParameters = true
        };
        options.Converters.Add(new JsonStringEnumConverter(allowIntegerValues: false));
        return options;
    }
}
