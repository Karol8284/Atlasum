using System.Text.Json;
using Atlasum.Core.Inventory;

namespace Atlasum.Infrastructure.Vault;

/// <summary>
/// Stores a logical vault made of independent disk-backed Cryptomator vault mappings.
/// </summary>
public sealed class LocalLogicalVaultCatalog
{
    private readonly object _sync = new();
    private readonly string _catalogDirectory;
    private readonly string _catalogPath;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    public LocalLogicalVaultCatalog(string? catalogDirectory = null)
    {
        _catalogDirectory = string.IsNullOrWhiteSpace(catalogDirectory)
            ? GetDefaultCatalogDirectory()
            : Path.GetFullPath(catalogDirectory);
        _catalogPath = Path.Combine(_catalogDirectory, "logical-vaults.json");
        Directory.CreateDirectory(_catalogDirectory);
    }

    public LogicalArchiveVault Register(
        string name,
        string sharedMountRoot,
        IReadOnlyList<LogicalVaultDiskMapping> mappings)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(sharedMountRoot);
        ArgumentNullException.ThrowIfNull(mappings);
        if (mappings.Count == 0)
        {
            throw new ArgumentException("A logical vault must contain at least one disk mapping.");
        }

        var fullSharedMountRoot = Path.GetFullPath(sharedMountRoot);
        var normalizedMappings = mappings
            .Select(NormalizeMapping)
            .ToArray();
        if (normalizedMappings.Select(mapping => mapping.DiskId).Distinct().Count()
            != normalizedMappings.Length)
        {
            throw new ArgumentException("Each disk can be mapped only once in one logical vault.");
        }
        if (normalizedMappings.Select(mapping => mapping.MountSubfolderName)
            .Distinct(StringComparer.OrdinalIgnoreCase).Count()
            != normalizedMappings.Length)
        {
            throw new ArgumentException("Mount subfolder names must be unique.");
        }

        lock (_sync)
        {
            var vaults = ReadVaults();
            var existing = vaults.FirstOrDefault(vault =>
                string.Equals(vault.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));

            if (existing is not null)
            {
                var updated = existing with
                {
                    Name = name.Trim(),
                    SharedMountRoot = fullSharedMountRoot,
                    Mappings = normalizedMappings,
                    IsHidden = false,
                    UpdatedAtUtc = DateTime.UtcNow
                };
                Replace(vaults, updated);
                WriteVaults(vaults);
                return updated;
            }

            var vault = new LogicalArchiveVault(
                Guid.NewGuid(),
                name.Trim(),
                fullSharedMountRoot,
                normalizedMappings,
                false,
                DateTime.UtcNow);
            vaults.Add(vault);
            WriteVaults(vaults);
            return vault;
        }
    }

    public IReadOnlyList<LogicalArchiveVault> List(bool includeHidden = false)
    {
        lock (_sync)
        {
            return ReadVaults()
                .Where(vault => includeHidden || !vault.IsHidden)
                .OrderBy(vault => vault.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
    }

    public LogicalArchiveVault? Get(Guid vaultId)
    {
        lock (_sync)
        {
            return ReadVaults().FirstOrDefault(vault =>
                vault.Id == vaultId && !vault.IsHidden);
        }
    }

    public bool Hide(Guid vaultId)
    {
        lock (_sync)
        {
            var vaults = ReadVaults();
            var vault = vaults.FirstOrDefault(entry => entry.Id == vaultId);
            if (vault is null)
            {
                return false;
            }

            Replace(vaults, vault with
            {
                IsHidden = true,
                UpdatedAtUtc = DateTime.UtcNow
            });
            WriteVaults(vaults);
            return true;
        }
    }

    private static LogicalVaultDiskMapping NormalizeMapping(
        LogicalVaultDiskMapping mapping)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        ArgumentException.ThrowIfNullOrWhiteSpace(mapping.MountSubfolderName);
        ArgumentException.ThrowIfNullOrWhiteSpace(mapping.VaultRelativePath);

        var safeSubfolderName = mapping.MountSubfolderName.Trim()
            .Replace(Path.DirectorySeparatorChar, '_')
            .Replace(Path.AltDirectorySeparatorChar, '_');
        if (safeSubfolderName is "." or "..")
        {
            throw new ArgumentException("Mount subfolder name is invalid.");
        }

        var relativeVaultPath = mapping.VaultRelativePath.Trim();
        if (Path.IsPathRooted(relativeVaultPath))
        {
            throw new ArgumentException("Vault relative path must stay inside a disk.");
        }
        var segments = relativeVaultPath.Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0
            || segments.Any(segment =>
                segment is "." or ".."))
        {
            throw new ArgumentException("Vault relative path must stay inside a disk.");
        }

        return mapping with
        {
            MountSubfolderName = safeSubfolderName,
            VaultRelativePath = mapping.VaultRelativePath.Trim()
        };
    }

    private void Replace(
        List<LogicalArchiveVault> vaults,
        LogicalArchiveVault replacement)
    {
        var index = vaults.FindIndex(vault => vault.Id == replacement.Id);
        if (index >= 0)
        {
            vaults[index] = replacement;
        }
    }

    private List<LogicalArchiveVault> ReadVaults()
    {
        if (!File.Exists(_catalogPath))
        {
            return [];
        }

        try
        {
            using var stream = File.OpenRead(_catalogPath);
            return JsonSerializer.Deserialize<List<LogicalArchiveVault>>(stream, JsonOptions) ?? [];
        }
        catch (JsonException)
        {
            throw new InvalidOperationException(
                "The logical vault catalog is malformed.");
        }
    }

    private void WriteVaults(IReadOnlyList<LogicalArchiveVault> vaults)
    {
        var temporaryPath = _catalogPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var document = JsonSerializer.SerializeToUtf8Bytes(vaults, JsonOptions);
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

            File.Move(temporaryPath, _catalogPath, overwrite: true);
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

    private static string GetDefaultCatalogDirectory()
    {
        var localApplicationData = Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData);
        var basePath = string.IsNullOrWhiteSpace(localApplicationData)
            ? Path.GetTempPath()
            : localApplicationData;
        return Path.Combine(basePath, "Atlasum", "Vaults");
    }
}

public sealed record LogicalArchiveVault(
    Guid Id,
    string Name,
    string SharedMountRoot,
    IReadOnlyList<LogicalVaultDiskMapping> Mappings,
    bool IsHidden,
    DateTime UpdatedAtUtc);

public sealed record LogicalVaultDiskMapping(
    Guid DiskId,
    string DiskLabel,
    string VaultRelativePath,
    string MountSubfolderName);

public sealed record LogicalVaultMountStatus(
    LogicalArchiveVault Vault,
    IReadOnlyList<LogicalVaultMappingStatus> Mappings,
    bool IsComplete);

public sealed record LogicalVaultMappingStatus(
    LogicalVaultDiskMapping Mapping,
    ArchiveDiskAvailability Availability,
    bool VaultExists,
    string? MountPoint);
