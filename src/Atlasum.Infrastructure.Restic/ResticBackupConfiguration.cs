using System.Text.Json;
using System.Text.Json.Serialization;
using Atlasum.Application.Backup;

namespace Atlasum.Infrastructure.Restic;

public sealed class ResticBackupConfiguration
{
    private static readonly JsonSerializerOptions s_jsonOptions = CreateJsonOptions();
    public int Version { get; init; } = 1;
    public string ExecutablePath { get; init; } = "restic";
    public Dictionary<string, string> Repositories { get; init; } = [];
    public string? CacheDirectory { get; init; }
    public List<BackupJobDefinition> Jobs { get; init; } = [];

    public static ResticBackupConfiguration Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var fullPath = Path.GetFullPath(path);
        using var stream = new FileStream(
            fullPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read);
        var configuration = JsonSerializer.Deserialize<ResticBackupConfiguration>(
            stream,
            s_jsonOptions)
            ?? throw new InvalidDataException(
                "The backup worker configuration is empty.");
        configuration.Validate();
        return configuration;
    }

    public ResticOptions ToResticOptions() =>
        new()
        {
            ExecutablePath = ExecutablePath,
            Repositories = Repositories,
            CacheDirectory = CacheDirectory
        };

    public static async Task SaveTriggerPolicyAsync(
        string path,
        Guid jobId,
        BackupTriggerPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        var fullPath = Path.GetFullPath(path);
        var configuration = Load(fullPath);
        var jobIndex = configuration.Jobs.FindIndex(job => job.JobId == jobId);
        if (jobIndex < 0)
        {
            throw new KeyNotFoundException($"Backup job '{jobId}' does not exist.");
        }

        configuration.Jobs[jobIndex] = configuration.Jobs[jobIndex] with
        {
            Triggers = policy
        };
        configuration.Validate();
        var temporaryPath = fullPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(
                             temporaryPath,
                             FileMode.CreateNew,
                             FileAccess.Write,
                             FileShare.None,
                             4096,
                             FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await JsonSerializer.SerializeAsync(
                    stream,
                    configuration,
                    s_jsonOptions);
                await stream.FlushAsync();
            }

            File.Move(temporaryPath, fullPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    private void Validate()
    {
        if (Version != 1)
        {
            throw new InvalidDataException(
                $"Unsupported backup worker configuration version: {Version}.");
        }

        if (string.IsNullOrWhiteSpace(ExecutablePath))
        {
            throw new InvalidDataException(
                "The restic executable path cannot be empty.");
        }

        if (Repositories.Count == 0)
        {
            throw new InvalidDataException(
                "At least one logical repository must be configured.");
        }

        if (Repositories.Any(item =>
                string.IsNullOrWhiteSpace(item.Key) ||
                string.IsNullOrWhiteSpace(item.Value)))
        {
            throw new InvalidDataException(
                "Every logical repository must have a non-empty identifier and location.");
        }

        if (Jobs.Count == 0)
        {
            throw new InvalidDataException(
                "At least one backup job must be configured.");
        }

        foreach (var job in Jobs)
        {
            if (job.JobId == Guid.Empty ||
                string.IsNullOrWhiteSpace(job.RepositoryId) ||
                string.IsNullOrWhiteSpace(job.SourcePath))
            {
                throw new InvalidDataException(
                    "Every backup job requires an id, repository id and source path.");
            }

            if (!Repositories.ContainsKey(job.RepositoryId))
            {
                throw new InvalidDataException(
                    $"Backup job '{job.JobId}' references unknown repository '{job.RepositoryId}'.");
            }

        }

        if (Jobs.Select(job => job.JobId).Distinct().Count() != Jobs.Count)
        {
            throw new InvalidDataException(
                "Backup job identifiers must be unique.");
        }
    }

    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            WriteIndented = true
        };
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }
}
