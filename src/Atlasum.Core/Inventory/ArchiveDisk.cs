namespace Atlasum.Core.Inventory;

/// <summary>
/// Identifies one physical archive disk independently from its Windows drive letter.
/// </summary>
public sealed record ArchiveDisk(
    Guid Id,
    string StableIdentity,
    string Label,
    long SizeBytes,
    string? VolumeSerial,
    DateTime UpdatedAtUtc,
    string? KnownRootPath = null);

/// <summary>
/// Represents whether a known archive disk is reachable at its last known location.
/// </summary>
public sealed record ArchiveDiskStatus(
    ArchiveDisk Disk,
    string? RootPath,
    ArchiveDiskAvailability Availability);

/// <summary>
/// Lists and checks archive disks registered by the current host.
/// </summary>
public interface IArchiveDiskCatalog
{
    IReadOnlyList<ArchiveDisk> List();

    ArchiveDiskStatus GetStatus(ArchiveDisk disk);
}

/// <summary>
/// Selects an online archive disk for a planned write without changing files.
/// </summary>
public interface IArchiveDiskWriteRouter
{
    ArchiveDiskWriteSelection Select(
        long requiredBytes,
        long safetyReserveBytes,
        Guid? preferredDiskId = null);
}

public sealed record ArchiveDiskWriteSelection(
    ArchiveDisk Disk,
    string RootPath,
    long AvailableBytes,
    long RequiredBytes,
    bool IsAutomatic);

public enum ArchiveDiskAvailability
{
    Online,
    Offline,
    Unknown
}
