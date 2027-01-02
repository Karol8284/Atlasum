using Atlasum.Core.Inventory;

namespace Atlasum.Infrastructure.Vault;

/// <summary>
/// Coordinates independent Cryptomator vaults under one logical host mount root.
/// </summary>
public sealed class LogicalVaultMountCoordinator
{
    private readonly LocalLogicalVaultCatalog _catalog;
    private readonly IArchiveDiskCatalog _diskCatalog;
    private readonly CryptomatorCliService _cryptomator;

    public LogicalVaultMountCoordinator(
        LocalLogicalVaultCatalog catalog,
        IArchiveDiskCatalog diskCatalog,
        CryptomatorCliService cryptomator)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _diskCatalog = diskCatalog ?? throw new ArgumentNullException(nameof(diskCatalog));
        _cryptomator = cryptomator ?? throw new ArgumentNullException(nameof(cryptomator));
    }

    public LogicalVaultMountStatus GetStatus(Guid vaultId)
    {
        var vault = _catalog.Get(vaultId)
            ?? throw new InvalidOperationException(
                $"Logical vault was not found: {vaultId:D}");
        return GetStatus(vault);
    }

    public LogicalVaultMountStatus GetStatus(LogicalArchiveVault vault)
    {
        ArgumentNullException.ThrowIfNull(vault);

        var mappingStatuses = new List<LogicalVaultMappingStatus>();
        foreach (var mapping in vault.Mappings)
        {
            var disk = _diskCatalog.List().FirstOrDefault(entry =>
                entry.Id == mapping.DiskId);
            if (disk is null)
            {
                mappingStatuses.Add(new LogicalVaultMappingStatus(
                    mapping,
                    ArchiveDiskAvailability.Offline,
                    false,
                    Path.Combine(vault.SharedMountRoot, mapping.MountSubfolderName)));
                continue;
            }

            var diskStatus = _diskCatalog.GetStatus(disk);
            var vaultPath = diskStatus.RootPath is null
                ? null
                : Path.GetFullPath(
                    Path.Combine(diskStatus.RootPath, mapping.VaultRelativePath));
            var mountPoint = Path.GetFullPath(
                Path.Combine(vault.SharedMountRoot, mapping.MountSubfolderName));
            var vaultExists = vaultPath is not null
                && diskStatus.Availability == ArchiveDiskAvailability.Online
                && Directory.Exists(vaultPath);

            mappingStatuses.Add(new LogicalVaultMappingStatus(
                mapping,
                diskStatus.Availability,
                vaultExists,
                mountPoint));
        }

        return new LogicalVaultMountStatus(
            vault,
            mappingStatuses,
            mappingStatuses.Count > 0
                && mappingStatuses.All(status =>
                    status.Availability == ArchiveDiskAvailability.Online
                    && status.VaultExists));
    }

    public async Task<LogicalVaultUnlockResult> UnlockAsync(
        Guid vaultId,
        IReadOnlyDictionary<Guid, string> passwords,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(passwords);
        var vault = _catalog.Get(vaultId)
            ?? throw new InvalidOperationException(
                $"Logical vault was not found: {vaultId:D}");

        var status = GetStatus(vault);
        var mountedThisOperation = new List<string>();
        var failures = new List<string>();

        foreach (var mappingStatus in status.Mappings)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (mappingStatus.Availability != ArchiveDiskAvailability.Online
                || !mappingStatus.VaultExists)
            {
                failures.Add(
                    $"Disk {mappingStatus.Mapping.DiskLabel} is OFFLINE or Vault path is missing.");
                continue;
            }
            if (!passwords.TryGetValue(
                    mappingStatus.Mapping.DiskId,
                    out var password)
                || string.IsNullOrWhiteSpace(password))
            {
                failures.Add(
                    $"Password is missing for disk {mappingStatus.Mapping.DiskLabel}.");
                continue;
            }
            if (mappingStatus.MountPoint is null)
            {
                failures.Add(
                    $"Mount point is missing for disk {mappingStatus.Mapping.DiskLabel}.");
                continue;
            }

            var disk = _diskCatalog.List().First(entry =>
                entry.Id == mappingStatus.Mapping.DiskId);
            var diskStatus = _diskCatalog.GetStatus(disk);
            if (diskStatus.RootPath is null)
            {
                failures.Add(
                    $"Disk {mappingStatus.Mapping.DiskLabel} is not mounted.");
                continue;
            }

            var vaultPath = Path.GetFullPath(
                Path.Combine(
                    diskStatus.RootPath,
                    mappingStatus.Mapping.VaultRelativePath));
            Directory.CreateDirectory(mappingStatus.MountPoint);

            var result = await _cryptomator.UnlockAsync(
                vaultPath,
                mappingStatus.MountPoint,
                password,
                cancellationToken);
            if (!result.IsSuccess)
            {
                failures.Add(
                    $"Disk {mappingStatus.Mapping.DiskLabel}: {result.Message}");
                continue;
            }

            mountedThisOperation.Add(mappingStatus.MountPoint);
        }

        if (failures.Count > 0)
        {
            foreach (var mountPoint in mountedThisOperation)
            {
                _cryptomator.LockMountPoint(mountPoint);
            }
            return new LogicalVaultUnlockResult(
                false,
                GetStatus(vault),
                failures);
        }

        return new LogicalVaultUnlockResult(
            true,
            GetStatus(vault),
            []);
    }

    public IReadOnlyList<CryptomatorCliResult> Lock(Guid vaultId)
    {
        var vault = _catalog.Get(vaultId)
            ?? throw new InvalidOperationException(
                $"Logical vault was not found: {vaultId:D}");

        var results = new List<CryptomatorCliResult>();
        foreach (var mapping in vault.Mappings)
        {
            var mountPoint = Path.GetFullPath(
                Path.Combine(vault.SharedMountRoot, mapping.MountSubfolderName));
            results.Add(_cryptomator.LockMountPoint(mountPoint));
        }
        return results;
    }
}

public sealed record LogicalVaultUnlockResult(
    bool IsSuccess,
    LogicalVaultMountStatus Status,
    IReadOnlyList<string> Failures);
