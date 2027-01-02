using Atlasum.Core.Inventory;
using Atlasum.Infrastructure.FileSystem;

namespace Atlasum.IntegrationTests;

public sealed class LocalArchiveDiskWriteRouterTests
{
    [Fact]
    public void Select_ManualDisk_RequiresOnlineDiskAndSafeCapacity()
    {
        var first = CreateDisk("Dysk 1");
        var second = CreateDisk("Dysk 2");
        var catalog = new StubArchiveDiskCatalog(
            [first, second],
            new Dictionary<Guid, (ArchiveDiskAvailability, string?, long?)>
            {
                [first.Id] = (ArchiveDiskAvailability.Online, "D:\\", 1_000),
                [second.Id] = (ArchiveDiskAvailability.Offline, null, 10_000)
            });
        var router = new LocalArchiveDiskWriteRouter(
            catalog,
            status => catalog.Capacities[status.Disk.Id].AvailableBytes);

        var selection = router.Select(
            requiredBytes: 500,
            safetyReserveBytes: 250,
            preferredDiskId: first.Id);

        Assert.Equal(first.Id, selection.Disk.Id);
        Assert.False(selection.IsAutomatic);
        Assert.Equal(500, selection.RequiredBytes);
    }

    [Fact]
    public void Select_ManualDisk_RejectsInsufficientCapacity()
    {
        var disk = CreateDisk("Dysk");
        var catalog = new StubArchiveDiskCatalog(
            [disk],
            new Dictionary<Guid, (ArchiveDiskAvailability, string?, long?)>
            {
                [disk.Id] = (ArchiveDiskAvailability.Online, "D:\\", 100)
            });
        var router = new LocalArchiveDiskWriteRouter(
            catalog,
            status => catalog.Capacities[status.Disk.Id].AvailableBytes);

        var exception = Assert.Throws<InvalidOperationException>(() =>
            router.Select(
                requiredBytes: 80,
                safetyReserveBytes: 30,
                preferredDiskId: disk.Id));

        Assert.Contains("offline or does not have enough safe capacity", exception.Message);
    }

    [Fact]
    public void Select_Automatic_ChoosesOnlineDiskWithMostSpace()
    {
        var smaller = CreateDisk("Mniejszy");
        var larger = CreateDisk("Większy");
        var offline = CreateDisk("Offline");
        var catalog = new StubArchiveDiskCatalog(
            [smaller, larger, offline],
            new Dictionary<Guid, (ArchiveDiskAvailability, string?, long?)>
            {
                [smaller.Id] = (ArchiveDiskAvailability.Online, "D:\\", 1_000),
                [larger.Id] = (ArchiveDiskAvailability.Online, "E:\\", 5_000),
                [offline.Id] = (ArchiveDiskAvailability.Offline, null, 20_000)
            });
        var router = new LocalArchiveDiskWriteRouter(
            catalog,
            status => catalog.Capacities[status.Disk.Id].AvailableBytes);

        var selection = router.Select(requiredBytes: 100, safetyReserveBytes: 100);

        Assert.Equal(larger.Id, selection.Disk.Id);
        Assert.True(selection.IsAutomatic);
        Assert.Equal(5_000, selection.AvailableBytes);
    }

    [Fact]
    public void Select_Automatic_FailsWhenReserveCannotBeMaintained()
    {
        var disk = CreateDisk("Dysk");
        var catalog = new StubArchiveDiskCatalog(
            [disk],
            new Dictionary<Guid, (ArchiveDiskAvailability, string?, long?)>
            {
                [disk.Id] = (ArchiveDiskAvailability.Online, "D:\\", 150)
            });
        var router = new LocalArchiveDiskWriteRouter(
            catalog,
            status => catalog.Capacities[status.Disk.Id].AvailableBytes);

        Assert.Throws<InvalidOperationException>(() =>
            router.Select(requiredBytes: 100, safetyReserveBytes: 100));
    }

    private static ArchiveDisk CreateDisk(string label)
    {
        return new ArchiveDisk(
            Guid.NewGuid(),
            Guid.NewGuid().ToString("N"),
            label,
            1_000_000,
            null,
            DateTime.UtcNow);
    }

    private sealed class StubArchiveDiskCatalog(
        IReadOnlyList<ArchiveDisk> disks,
        IReadOnlyDictionary<Guid, (ArchiveDiskAvailability Availability, string? RootPath, long? AvailableBytes)> statuses)
        : IArchiveDiskCatalog
    {
        public IReadOnlyList<ArchiveDisk> List() => disks;

        public IReadOnlyDictionary<Guid, (ArchiveDiskAvailability Availability, string? RootPath, long? AvailableBytes)> Capacities =>
            statuses;

        public ArchiveDiskStatus GetStatus(ArchiveDisk disk)
        {
            var status = statuses[disk.Id];
            return new ArchiveDiskStatus(disk, status.RootPath, status.Availability);
        }
    }
}
