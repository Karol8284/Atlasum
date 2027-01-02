using Atlasum.Core.Inventory;

namespace Atlasum.Infrastructure.FileSystem;

/// <summary>
/// Selects an online registered disk using host-local drive capacity.
/// </summary>
public sealed class LocalArchiveDiskWriteRouter : IArchiveDiskWriteRouter
{
    private readonly IArchiveDiskCatalog _diskCatalog;
    private readonly Func<ArchiveDiskStatus, long?> _capacityProvider;

    public LocalArchiveDiskWriteRouter(IArchiveDiskCatalog diskCatalog)
        : this(diskCatalog, static status =>
        {
            if (status.RootPath is null)
            {
                return null;
            }

            try
            {
                var drive = new DriveInfo(status.RootPath);
                return drive.IsReady ? drive.AvailableFreeSpace : null;
            }
            catch (Exception exception) when (
                exception is ArgumentException
                or IOException
                or UnauthorizedAccessException)
            {
                return null;
            }
        })
    {
    }

    public LocalArchiveDiskWriteRouter(
        IArchiveDiskCatalog diskCatalog,
        Func<ArchiveDiskStatus, long?> capacityProvider)
    {
        _diskCatalog = diskCatalog ?? throw new ArgumentNullException(nameof(diskCatalog));
        _capacityProvider = capacityProvider ?? throw new ArgumentNullException(nameof(capacityProvider));
    }

    public ArchiveDiskWriteSelection Select(
        long requiredBytes,
        long safetyReserveBytes,
        Guid? preferredDiskId = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(requiredBytes);
        ArgumentOutOfRangeException.ThrowIfNegative(safetyReserveBytes);

        var minimumCapacity = checked(requiredBytes + safetyReserveBytes);
        var candidates = _diskCatalog.List()
            .Select(BuildCandidate)
            .Where(candidate => candidate is not null)
            .Cast<ArchiveDiskWriteSelection>()
            .Where(candidate =>
                candidate.AvailableBytes >= minimumCapacity)
            .ToArray();

        if (preferredDiskId is not null)
        {
            var selected = candidates.FirstOrDefault(candidate =>
                candidate.Disk.Id == preferredDiskId.Value);
            return selected is null
                ? throw new InvalidOperationException(
                    "The selected disk is offline or does not have enough safe capacity.")
                : selected with { RequiredBytes = requiredBytes };
        }

        var automatic = candidates
            .OrderByDescending(candidate => candidate.AvailableBytes)
            .ThenBy(candidate => candidate.Disk.Label, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
        return automatic is null
            ? throw new InvalidOperationException(
                "No online archive disk has enough free space above the safety reserve.")
            : automatic with { IsAutomatic = true, RequiredBytes = requiredBytes };
    }

    private ArchiveDiskWriteSelection? BuildCandidate(ArchiveDisk disk)
    {
        var status = _diskCatalog.GetStatus(disk);
        if (status.Availability != ArchiveDiskAvailability.Online
            || string.IsNullOrWhiteSpace(status.RootPath))
        {
            return null;
        }

        var availableBytes = _capacityProvider(status);
        if (availableBytes is null)
        {
            return null;
        }

        return new ArchiveDiskWriteSelection(
            disk,
            status.RootPath,
            availableBytes.Value,
            0,
            false);
    }
}
