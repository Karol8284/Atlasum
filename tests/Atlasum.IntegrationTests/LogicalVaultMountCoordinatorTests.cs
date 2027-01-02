using Atlasum.Core.Inventory;
using Atlasum.Infrastructure.Vault;

namespace Atlasum.IntegrationTests;

public sealed class LogicalVaultMountCoordinatorTests
{
    [Fact]
    public void Register_IsPersistentAndHidePreservesMappings()
    {
        var tempDirectory = CreateTemporaryDirectory();
        var catalogDirectory = Path.Combine(tempDirectory, "logical");
        var sharedMountRoot = Path.Combine(tempDirectory, "mount");
        var catalog = new LocalLogicalVaultCatalog(catalogDirectory);
        var diskId = Guid.NewGuid();

        var vault = catalog.Register(
            "Rodzina",
            sharedMountRoot,
            [
                new LogicalVaultDiskMapping(
                    diskId,
                    "HDD-1",
                    "Vaults/Rodzina",
                    "HDD-1")
            ]);
        var restored = Assert.Single(
            new LocalLogicalVaultCatalog(catalogDirectory).List());
        var hidden = catalog.Hide(vault.Id);

        Assert.Equal(vault.Id, restored.Id);
        Assert.True(hidden);
        Assert.Empty(catalog.List());
        Assert.Single(catalog.List(includeHidden: true));
    }

    [Fact]
    public void Register_RejectsDuplicateDiskAndSubfolderMappings()
    {
        var tempDirectory = CreateTemporaryDirectory();
        var catalog = new LocalLogicalVaultCatalog(
            Path.Combine(tempDirectory, "logical"));
        var diskId = Guid.NewGuid();

        Assert.Throws<ArgumentException>(() =>
            catalog.Register(
                "Rodzina",
                Path.Combine(tempDirectory, "mount"),
                [
                    new LogicalVaultDiskMapping(
                        diskId,
                        "HDD-1",
                        "Vaults/Rodzina",
                        "HDD-1"),
                    new LogicalVaultDiskMapping(
                        diskId,
                        "HDD-2",
                        "Vaults/Rodzina2",
                        "HDD-2")
                ]));

        Assert.Throws<ArgumentException>(() =>
            catalog.Register(
                "Rodzina",
                Path.Combine(tempDirectory, "mount"),
                [
                    new LogicalVaultDiskMapping(
                        diskId,
                        "HDD-1",
                        "Vaults/Rodzina",
                        "HDD-1"),
                    new LogicalVaultDiskMapping(
                        Guid.NewGuid(),
                        "HDD-2",
                        "Vaults/Rodzina2",
                        "HDD-1")
                ]));
    }

    [Fact]
    public void Register_RejectsAbsoluteAndTraversalVaultPaths()
    {
        var tempDirectory = CreateTemporaryDirectory();
        var catalog = new LocalLogicalVaultCatalog(
            Path.Combine(tempDirectory, "logical"));

        Assert.Throws<ArgumentException>(() =>
            catalog.Register(
                "Rodzina",
                Path.Combine(tempDirectory, "mount"),
                [
                    new LogicalVaultDiskMapping(
                        Guid.NewGuid(),
                        "HDD-1",
                        Path.GetFullPath(Path.Combine(tempDirectory, "Vault")),
                        "HDD-1")
                ]));

        Assert.Throws<ArgumentException>(() =>
            catalog.Register(
                "Rodzina",
                Path.Combine(tempDirectory, "mount"),
                [
                    new LogicalVaultDiskMapping(
                        Guid.NewGuid(),
                        "HDD-1",
                        "../Vault",
                        "HDD-1")
                ]));
    }

    [Fact]
    public void GetStatus_WhenOneDiskIsOffline_IsNotComplete()
    {
        var tempDirectory = CreateTemporaryDirectory();
        var catalogDirectory = Path.Combine(tempDirectory, "logical");
        var sharedMountRoot = Path.Combine(tempDirectory, "mount");
        var catalog = new LocalLogicalVaultCatalog(catalogDirectory);
        var onlineDiskId = Guid.NewGuid();
        var offlineDiskId = Guid.NewGuid();
        var onlineRoot = Path.Combine(tempDirectory, "D");
        Directory.CreateDirectory(onlineRoot);

        var vault = catalog.Register(
            "Rodzina",
            sharedMountRoot,
            [
                new LogicalVaultDiskMapping(
                    onlineDiskId,
                    "HDD-1",
                    "Vault",
                    "HDD-1"),
                new LogicalVaultDiskMapping(
                    offlineDiskId,
                    "HDD-2",
                    "Vault",
                    "HDD-2")
            ]);

        var diskCatalog = new StubArchiveDiskCatalog([
            new ArchiveDisk(
                onlineDiskId,
                "online",
                "HDD-1",
                1_000,
                null,
                DateTime.UtcNow,
                onlineRoot),
            new ArchiveDisk(
                offlineDiskId,
                "offline",
                "HDD-2",
                1_000,
                null,
                DateTime.UtcNow,
                Path.Combine(tempDirectory, "E"))
        ]);
        Directory.CreateDirectory(
            Path.Combine(onlineRoot, "Vault"));

        var coordinator = new LogicalVaultMountCoordinator(
            catalog,
            diskCatalog,
            new CryptomatorCliService(null));
        var status = coordinator.GetStatus(vault);

        Assert.False(status.IsComplete);
        Assert.Equal(2, status.Mappings.Count);
        Assert.Contains(
            status.Mappings,
            mapping => mapping.Availability == ArchiveDiskAvailability.Offline);
    }

    private sealed class StubArchiveDiskCatalog(
        IReadOnlyList<ArchiveDisk> disks) : IArchiveDiskCatalog
    {
        public IReadOnlyList<ArchiveDisk> List() => disks;

        public ArchiveDiskStatus GetStatus(ArchiveDisk disk)
        {
            if (disk.Label.Contains("HDD-2", StringComparison.OrdinalIgnoreCase))
            {
                return new ArchiveDiskStatus(
                    disk,
                    disk.KnownRootPath,
                    ArchiveDiskAvailability.Offline);
            }

            return new ArchiveDiskStatus(
                disk,
                disk.KnownRootPath,
                ArchiveDiskAvailability.Online);
        }
    }

    private static string CreateTemporaryDirectory()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            "Atlasum.Tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
