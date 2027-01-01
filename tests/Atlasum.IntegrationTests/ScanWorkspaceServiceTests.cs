using Atlasum.Application.Scanning;
using Atlasum.Core.Inventory;
using Atlasum.Core.Persistence;
using Atlasum.Core.Storage;
using Atlasum.Infrastructure.FileSystem;
using Atlasum.Infrastructure.Persistence;

namespace Atlasum.IntegrationTests;

public sealed class ScanWorkspaceServiceTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Execute_ScopedScanPreservesExcludedFilesUntilAnUnrestrictedScan(
        bool useDepthLimit,
        bool useSave)
    {
        var directory = CreateTemporaryDirectory();
        var root = Directory.CreateDirectory(Path.Combine(directory, "root")).FullName;
        Directory.CreateDirectory(Path.Combine(root, "private"));
        File.WriteAllText(Path.Combine(root, "private", "keep.txt"), "keep");
        File.WriteAllText(Path.Combine(root, "removed.txt"), "removed");
        File.WriteAllText(Path.Combine(root, "visible.txt"), "before");

        try
        {
            var repository = new SqliteScanSessionRepository(Path.Combine(directory, "atlasum.db"));
            IScanSessionRepository target = useSave ? new SaveOnlyRepository(repository) : repository;
            var service = new ScanWorkspaceService(new LocalFileSystemScanner(), target);
            var fullOptions = new ScanOptions
            {
                IncludeHiddenAndSystemFiles = true,
                FollowReparsePoints = true
            };
            service.Execute(new ScanWorkspaceRequest(root, fullOptions));
            File.Delete(Path.Combine(root, "removed.txt"));
            File.WriteAllText(Path.Combine(root, "visible.txt"), "after update");
            var scopedOptions = useDepthLimit
                ? fullOptions with { MaximumDepth = 0 }
                : fullOptions with { ExcludedDirectoryPaths = ["private"] };

            var scoped = service.Execute(new ScanWorkspaceRequest(root, scopedOptions));
            var effective = repository.Get(scoped.ScanId)!;

            Assert.Empty(effective.Errors);
            Assert.Equal(3, effective.Files.Count);
            Assert.Contains(effective.Files, file => file.RelativePath == Path.Combine("private", "keep.txt"));
            Assert.Equal(12, effective.Files.Single(file => file.RelativePath == "visible.txt").SizeBytes);
            Assert.NotNull(repository.GetFile(scoped.ScanId, "removed.txt"));

            var full = service.Execute(new ScanWorkspaceRequest(root, fullOptions));
            Assert.Null(repository.GetFile(full.ScanId, "removed.txt"));
            Assert.Equal(2, repository.Get(full.ScanId)!.Files.Count);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    public void Execute_AttributeFilteringPreservesMissingBaselineWithoutInventingErrors(
        bool includeHidden,
        bool followReparsePoints,
        bool useSave)
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            var repository = new SqliteScanSessionRepository(Path.Combine(directory, "atlasum.db"));
            IScanSessionRepository target = useSave ? new SaveOnlyRepository(repository) : repository;
            repository.Save(ScanSession.Create(Path.GetTempPath(), DateTime.UnixEpoch,
                DateTime.UnixEpoch, [CreateFile("filtered.txt", 10)], []));
            var service = new ScanWorkspaceService(new StubFileScanner([]), target);
            var result = service.Execute(new ScanWorkspaceRequest(Path.GetTempPath(), new ScanOptions
            {
                IncludeHiddenAndSystemFiles = includeHidden,
                FollowReparsePoints = followReparsePoints
            }));

            Assert.Empty(result.Report.Errors);
            Assert.Empty(repository.Get(result.ScanId)!.Errors);
            Assert.NotNull(repository.GetFile(result.ScanId, "filtered.txt"));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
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

    private sealed class SaveOnlyRepository(SqliteScanSessionRepository repository) : IScanSessionRepository
    {
        public void Save(ScanSession session) => repository.Save(session);
        public ScanSession? Get(Guid scanId) => repository.Get(scanId);
        public ScanSession? GetLatest() => repository.GetLatest();
        public IReadOnlyList<ScanSessionSummary> ListRecent(int take) => repository.ListRecent(take);
    }
}