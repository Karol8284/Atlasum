using Atlasum.Core.Inventory;
using Atlasum.Infrastructure.FileSystem;

namespace Atlasum.IntegrationTests;

public sealed class LocalArchiveDiskCatalogTests
{
    [Fact]
    public void Register_IsStableAcrossDriveLetter()
    {
        var tempDirectory = CreateTemporaryDirectory();
        var catalogDirectory = Path.Combine(tempDirectory, "catalog");
        var firstRoot = Path.Combine(tempDirectory, "D");
        var secondRoot = Path.Combine(tempDirectory, "E");
        Directory.CreateDirectory(firstRoot);
        Directory.CreateDirectory(secondRoot);
        var catalog = new LocalArchiveDiskCatalog(catalogDirectory);

        var first = catalog.Register("HDD-1", firstRoot, "A1B2C3D4", 1_000);
        var second = catalog.Register("HDD-1", secondRoot, "A1B2C3D4", 1_000);

        Assert.Equal(first.Id, second.Id);
        Assert.Equal(first.StableIdentity, second.StableIdentity);
    }

    [Fact]
    public void Register_WhenRootDoesNotExist_FailsClosed()
    {
        var tempDirectory = CreateTemporaryDirectory();
        var catalog = new LocalArchiveDiskCatalog(
            Path.Combine(tempDirectory, "catalog"));

        Assert.Throws<DirectoryNotFoundException>(() =>
            catalog.Register(
                "Missing",
                Path.Combine(tempDirectory, "missing"),
                "A1B2C3D4",
                1_000));
    }

    [Fact]
    public void GetStatus_WhenMappedRootExists_IsOnline()
    {
        var tempDirectory = CreateTemporaryDirectory();
        var root = Path.Combine(tempDirectory, "disk");
        Directory.CreateDirectory(root);
        var catalog = new LocalArchiveDiskCatalog(
            Path.Combine(tempDirectory, "catalog"));
        var disk = catalog.Register("HDD-1", root, "A1B2C3D4", 1_000);

        var status = catalog.GetStatus(
            disk,
            new Dictionary<string, string>
            {
                [disk.StableIdentity] = root
            });

        Assert.Equal(ArchiveDiskAvailability.Online, status.Availability);
        Assert.Equal(root, status.RootPath);
    }

    [Fact]
    public void GetStatus_WhenMappedRootIsMissing_IsOffline()
    {
        var tempDirectory = CreateTemporaryDirectory();
        var catalog = new LocalArchiveDiskCatalog(
            Path.Combine(tempDirectory, "catalog"));
        var disk = catalog.Register(
            "HDD-1",
            CreateTemporaryDirectory(),
            "A1B2C3D4",
            1_000);
        var missingRoot = Path.Combine(tempDirectory, "missing");

        var status = catalog.GetStatus(
            disk,
            new Dictionary<string, string>
            {
                [disk.StableIdentity] = missingRoot
            });

        Assert.Equal(ArchiveDiskAvailability.Offline, status.Availability);
        Assert.Equal(missingRoot, status.RootPath);
    }

    [Fact]
    public void List_RestoresDiskCatalogAcrossInstances()
    {
        var tempDirectory = CreateTemporaryDirectory();
        var root = Path.Combine(tempDirectory, "disk");
        Directory.CreateDirectory(root);
        var catalogDirectory = Path.Combine(tempDirectory, "catalog");

        var firstCatalog = new LocalArchiveDiskCatalog(catalogDirectory);
        var disk = firstCatalog.Register("HDD-1", root, "A1B2C3D4", 1_000);
        var secondCatalog = new LocalArchiveDiskCatalog(catalogDirectory);

        var restored = Assert.Single(secondCatalog.List());
        Assert.Equal(disk.Id, restored.Id);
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
