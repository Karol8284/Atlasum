using Atlasum.Infrastructure.FileSystem;

namespace Atlasum.IntegrationTests;

public sealed class LocalHostLocationRegistryTests
{
    [Fact]
    public void Hide_PreservesDirectoryAndStopsResolve()
    {
        var tempDirectory = CreateTemporaryDirectory();
        var sourceDirectory = Path.Combine(tempDirectory, "source");
        var registryDirectory = Path.Combine(tempDirectory, "registry");
        Directory.CreateDirectory(sourceDirectory);
        var registry = new LocalHostLocationRegistry(registryDirectory);

        var location = registry.Register(
            "Archiwum",
            sourceDirectory,
            HostLocationKind.Source);
        var hidden = registry.Hide(location.Id);

        Assert.True(hidden);
        Assert.True(Directory.Exists(sourceDirectory));
        Assert.Empty(registry.List());
        Assert.Single(registry.List(includeHidden: true));
        Assert.Null(registry.ResolveFullPath(location.Id));
    }

    [Fact]
    public void Register_IsIdempotentByKindAndCanonicalPath()
    {
        var tempDirectory = CreateTemporaryDirectory();
        var sourceDirectory = Path.Combine(tempDirectory, "source");
        Directory.CreateDirectory(sourceDirectory);
        var registry = new LocalHostLocationRegistry(
            Path.Combine(tempDirectory, "registry"));

        var first = registry.Register("Pierwsza", sourceDirectory, HostLocationKind.Source);
        var second = registry.Register("Druga", sourceDirectory, HostLocationKind.Source);

        Assert.Equal(first.Id, second.Id);
        Assert.Equal("Druga", second.Label);
        Assert.Single(registry.List());
    }

    [Fact]
    public void Register_WhenDirectoryDoesNotExist_FailsClosed()
    {
        var tempDirectory = CreateTemporaryDirectory();
        var registry = new LocalHostLocationRegistry(
            Path.Combine(tempDirectory, "registry"));

        Assert.Throws<DirectoryNotFoundException>(() =>
            registry.Register(
                "Brak",
                Path.Combine(tempDirectory, "missing"),
                HostLocationKind.Source));
    }

    [Fact]
    public void Register_WhenHiddenLocationReappears_RestoresVisibleEntry()
    {
        var tempDirectory = CreateTemporaryDirectory();
        var sourceDirectory = Path.Combine(tempDirectory, "source");
        Directory.CreateDirectory(sourceDirectory);
        var registry = new LocalHostLocationRegistry(
            Path.Combine(tempDirectory, "registry"));

        var location = registry.Register("Archiwum", sourceDirectory, HostLocationKind.Source);
        registry.Hide(location.Id);
        var restored = registry.Register("Archiwum", sourceDirectory, HostLocationKind.Source);

        Assert.Equal(location.Id, restored.Id);
        Assert.False(restored.IsHidden);
        Assert.Equal(sourceDirectory, registry.ResolveFullPath(location.Id));
    }

    [Fact]
    public void Read_WhenRegistryJsonIsMalformed_FailsExplicitly()
    {
        var tempDirectory = CreateTemporaryDirectory();
        var registryDirectory = Path.Combine(tempDirectory, "registry");
        Directory.CreateDirectory(registryDirectory);
        File.WriteAllText(Path.Combine(registryDirectory, "locations.json"), "{bad");
        var registry = new LocalHostLocationRegistry(registryDirectory);

        Assert.Throws<InvalidOperationException>(() => registry.List());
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
