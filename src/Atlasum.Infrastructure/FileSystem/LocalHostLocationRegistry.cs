using System.Text.Json;

namespace Atlasum.Infrastructure.FileSystem;

/// <summary>
/// Stores host-managed source and backup locations without exposing them to shared application contracts.
/// </summary>
public sealed class LocalHostLocationRegistry
{
    private readonly object _sync = new();
    private readonly string _registryPath;
    private readonly string _registryDirectory;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    public LocalHostLocationRegistry(string? registryDirectory = null)
    {
        _registryDirectory = string.IsNullOrWhiteSpace(registryDirectory)
            ? GetDefaultRegistryDirectory()
            : Path.GetFullPath(registryDirectory);
        _registryPath = Path.Combine(_registryDirectory, "locations.json");
        Directory.CreateDirectory(_registryDirectory);
    }

    public HostLocation Register(
        string label,
        string fullPath,
        HostLocationKind kind)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        ArgumentException.ThrowIfNullOrWhiteSpace(fullPath);

        var canonicalPath = Path.GetFullPath(fullPath);
        if (!Directory.Exists(canonicalPath))
        {
            throw new DirectoryNotFoundException(
                $"Location directory was not found: {canonicalPath}");
        }

        lock (_sync)
        {
            var entries = ReadEntries();
            var existing = entries.FirstOrDefault(entry =>
                entry.Kind == kind
                && string.Equals(
                    entry.FullPath,
                    canonicalPath,
                    OperatingSystem.IsWindows()
                        ? StringComparison.OrdinalIgnoreCase
                        : StringComparison.Ordinal));

            if (existing is not null)
            {
                if (existing.IsHidden || !string.Equals(existing.Label, label.Trim(), StringComparison.Ordinal))
                {
                    existing = existing with
                    {
                        Label = label.Trim(),
                        IsHidden = false,
                        UpdatedAtUtc = DateTime.UtcNow
                    };
                    Replace(entries, existing);
                    WriteEntries(entries);
                }
                return existing;
            }

            var location = new HostLocation(
                Guid.NewGuid(),
                label.Trim(),
                kind,
                canonicalPath,
                false,
                DateTime.UtcNow);
            entries.Add(location);
            WriteEntries(entries);
            return location;
        }
    }

    public IReadOnlyList<HostLocation> List(bool includeHidden = false)
    {
        lock (_sync)
        {
            return ReadEntries()
                .Where(entry => includeHidden || !entry.IsHidden)
                .OrderBy(entry => entry.Kind)
                .ThenBy(entry => entry.Label, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
    }

    public bool Hide(Guid locationId)
    {
        lock (_sync)
        {
            var entries = ReadEntries();
            var location = entries.FirstOrDefault(entry => entry.Id == locationId);
            if (location is null)
            {
                return false;
            }

            var hidden = location with
            {
                IsHidden = true,
                UpdatedAtUtc = DateTime.UtcNow
            };
            Replace(entries, hidden);
            WriteEntries(entries);
            return true;
        }
    }

    public string? ResolveFullPath(Guid locationId)
    {
        lock (_sync)
        {
            var location = ReadEntries().FirstOrDefault(entry =>
                entry.Id == locationId && !entry.IsHidden);
            if (location is null)
            {
                return null;
            }

            return Directory.Exists(location.FullPath)
                ? Path.GetFullPath(location.FullPath)
                : null;
        }
    }

    private void Replace(List<HostLocation> entries, HostLocation replacement)
    {
        var index = entries.FindIndex(entry => entry.Id == replacement.Id);
        if (index >= 0)
        {
            entries[index] = replacement;
        }
    }

    private List<HostLocation> ReadEntries()
    {
        if (!File.Exists(_registryPath))
        {
            return [];
        }

        try
        {
            using var stream = File.OpenRead(_registryPath);
            return JsonSerializer.Deserialize<List<HostLocation>>(stream, JsonOptions) ?? [];
        }
        catch (JsonException)
        {
            throw new InvalidOperationException(
                "The local host location registry is malformed.");
        }
    }

    private void WriteEntries(IReadOnlyList<HostLocation> entries)
    {
        var temporaryPath = _registryPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var document = JsonSerializer.SerializeToUtf8Bytes(entries, JsonOptions);
            using (var stream = new FileStream(
                temporaryPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None))
            {
                stream.Write(document);
                stream.Flush();
            }

            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(
                    temporaryPath,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }

            File.Move(temporaryPath, _registryPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                try
                {
                    File.Delete(temporaryPath);
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }
    }

    private static string GetDefaultRegistryDirectory()
    {
        var localApplicationData = Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData);
        var basePath = string.IsNullOrWhiteSpace(localApplicationData)
            ? Path.GetTempPath()
            : localApplicationData;
        return Path.Combine(basePath, "Atlasum");
    }
}

public sealed record HostLocation(
    Guid Id,
    string Label,
    HostLocationKind Kind,
    string FullPath,
    bool IsHidden,
    DateTime UpdatedAtUtc);

public enum HostLocationKind
{
    Source,
    ResticRepository,
    CryptomatorVault
}
