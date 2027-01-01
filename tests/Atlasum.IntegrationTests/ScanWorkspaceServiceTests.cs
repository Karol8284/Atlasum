using Atlasum.Application.Scanning;
using Atlasum.Core.Inventory;
using Atlasum.Core.Storage;
using Atlasum.Infrastructure.Persistence;
using Atlasum.Infrastructure.Scanning;

namespace Atlasum.IntegrationTests;

public sealed class ScanWorkspaceServiceTests
{
    [Fact]
    public void LocalVolumeIdentity_UsesSerialWithoutCapacity()
    {
        var provider = new LocalStorageVolumeIdentityProvider();
        var resolved = provider.TryResolve(Path.GetTempPath(), out var identity);

        if (!resolved)
        {
            Assert.Null(identity);
            return;
        }

        Assert.True(OperatingSystem.IsWindows());
        Assert.NotNull(identity);
        Assert.Equal($"windows-volume:{identity.SerialNumber}", identity.Identity);
    }

    [Fact]
    public void Execute_PersistsCompletedSessionAndReportsStructuredProgress()
    {
        var databasePath = Path.Combine(CreateTemporaryDirectory(), "atlasum.db");
        var startedAtUtc = DateTime.UnixEpoch;
        var scanner = new StubFileScanner(
        [
            new FileDiscovered(CreateFile("family/photo.jpg", 42)),
            new ScanFailed(new ScanError("family/private", "UnauthorizedAccessException", "Access denied.")),
            new FileDiscovered(CreateFile("family/notes.txt", 7))
        ]);
        var progress = new CollectingProgress();

        try
        {
            var repository = new SqliteScanSessionRepository(databasePath);
            var service = new ScanWorkspaceService(scanner, repository, new FixedTimeProvider(startedAtUtc));

            var result = service.Execute(new ScanWorkspaceRequest(Path.GetTempPath()), progress);

            Assert.True(result.UsedIncrementalPersistence);
            Assert.Equal(2, result.Report.FileCount);
            Assert.Equal(49, result.Report.TotalSizeBytes);
            Assert.Single(result.Report.Errors);
            Assert.NotEmpty(progress.Values);
            var finalProgress = progress.Values[^1];
            Assert.Equal(2, finalProgress.DiscoveredFileCount);
            Assert.Equal(1, finalProgress.ErrorCount);
            Assert.Equal(49, finalProgress.DiscoveredSizeBytes);

            var session = repository.Get(result.ScanId);
            Assert.NotNull(session);
            Assert.Equal(2, session.Files.Count);
            Assert.Single(session.Errors);
            Assert.Null(session.StorageVolumeId);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(databasePath)!, recursive: true);
        }
    }

    [Fact]
    public void Execute_registers_stable_storage_volume_on_session()
    {
        var directory = CreateTemporaryDirectory();
        var databasePath = Path.Combine(directory, "atlasum.db");
        var identity = new StorageVolumeIdentity(
            "test-volume:archive",
            "SERIAL",
            8_000_000_000,
            "Archive disk");

        try
        {
            var repository = new SqliteScanSessionRepository(databasePath);
            var volumeRepository = new SqliteStorageVolumeRepository(databasePath);
            var registration = new StorageVolumeRegistrationService(
                new StubStorageVolumeIdentityProvider(identity),
                volumeRepository);
            var service = new ScanWorkspaceService(
                new StubFileScanner([]),
                repository,
                storageVolumeRegistration: registration);

            var result = service.Execute(
                new ScanWorkspaceRequest(Path.GetTempPath()));
            var session = repository.Get(result.ScanId);

            Assert.NotNull(session);
            var volume = Assert.Single(volumeRepository.List());
            Assert.Equal(volume.Id, session.StorageVolumeId);
            Assert.Equal(identity.Identity, volume.Identity);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Execute_WhenCancelled_DiscardsPartialIncrementalSession()
    {
        var databasePath = Path.Combine(CreateTemporaryDirectory(), "atlasum.db");

        try
        {
            var repository = new SqliteScanSessionRepository(databasePath);
            var service = new ScanWorkspaceService(new CancellingFileScanner(), repository);

            Assert.Throws<OperationCanceledException>(() => service.Execute(new ScanWorkspaceRequest(Path.GetTempPath())));

            Assert.Empty(repository.ListIncomplete(10));
            Assert.Null(repository.GetLatest());
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(databasePath)!, recursive: true);
        }
    }

    private static FileRecord CreateFile(string relativePath, long sizeBytes)
    {
        return new FileRecord(
            relativePath,
            Path.GetFileName(relativePath),
            Path.GetExtension(relativePath),
            sizeBytes,
            DateTime.UnixEpoch,
            DateTime.UnixEpoch,
            DateTime.UnixEpoch,
            FileAttributes.Normal);
    }

    private static string CreateTemporaryDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "Atlasum.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private sealed class StubFileScanner(IReadOnlyList<ScanEvent> events) : IFileScanner
    {
        public IEnumerable<ScanEvent> Scan(
            string rootPath,
            ScanOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            foreach (var scanEvent in events)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return scanEvent;
            }
        }
    }

    private sealed class CollectingProgress : IProgress<ScanWorkspaceProgress>
    {
        public List<ScanWorkspaceProgress> Values { get; } = [];

        public void Report(ScanWorkspaceProgress value)
        {
            Values.Add(value);
        }
    }

    private sealed class CancellingFileScanner : IFileScanner
    {
        public IEnumerable<ScanEvent> Scan(
            string rootPath,
            ScanOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            for (var index = 0; index < 1_000; index++)
            {
                yield return new FileDiscovered(CreateFile($"partial-{index}.txt", 1));
            }

            throw new OperationCanceledException(cancellationToken);
        }
    }

    private sealed class StubStorageVolumeIdentityProvider(
        StorageVolumeIdentity identity)
        : IStorageVolumeIdentityProvider
    {
        public bool TryResolve(
            string path,
            out StorageVolumeIdentity? resolved)
        {
            resolved = identity;
            return true;
        }
    }

    private sealed class FixedTimeProvider(DateTime utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow()
        {
            return new DateTimeOffset(utcNow, TimeSpan.Zero);
        }
    }
}