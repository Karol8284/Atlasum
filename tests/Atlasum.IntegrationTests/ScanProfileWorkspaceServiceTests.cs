using Atlasum.Application.Scanning;
using Atlasum.Core.Inventory;
using Atlasum.Core.Persistence;
using Atlasum.Core.ScanProfiles;
using Atlasum.Infrastructure.Persistence;

namespace Atlasum.IntegrationTests;

public sealed class ScanProfileWorkspaceServiceTests
{
    [Fact]
    public void Execute_UsesTheNamedProfileRootAndOptions()
    {
        var databasePath = Path.Combine(CreateTemporaryDirectory(), "atlasum.db");
        var profile = new ScanProfile(
            Guid.NewGuid(),
            "Family",
            Path.GetTempPath(),
            true,
            true,
            4,
            ["cache"],
            DateTime.UnixEpoch);
        var scanner = new CapturingFileScanner();

        try
        {
            var workspaceService = new ScanWorkspaceService(scanner, new SqliteScanSessionRepository(databasePath));
            var service = new ScanProfileWorkspaceService(new StubScanProfileRepository(profile), workspaceService);

            var result = service.Execute(" Family ");

            Assert.Equal(1, result.Report.FileCount);
            Assert.Equal(Path.GetTempPath(), scanner.RootPath);
            Assert.NotNull(scanner.Options);
            Assert.True(scanner.Options.IncludeHiddenAndSystemFiles);
            Assert.True(scanner.Options.FollowReparsePoints);
            Assert.Equal(4, scanner.Options.MaximumDepth);
            Assert.Equal(["cache"], scanner.Options.ExcludedDirectoryPaths);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(databasePath)!, recursive: true);
        }
    }

    [Fact]
    public void Execute_WhenProfileDoesNotExist_RejectsTheRequest()
    {
        var workspaceService = new ScanWorkspaceService(new CapturingFileScanner(), new StubScanSessionRepository());
        var service = new ScanProfileWorkspaceService(new StubScanProfileRepository(null), workspaceService);

        Assert.Throws<InvalidOperationException>(() => service.Execute("Missing"));
    }

    private static string CreateTemporaryDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "Atlasum.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private sealed class CapturingFileScanner : IFileScanner
    {
        public string? RootPath { get; private set; }

        public ScanOptions? Options { get; private set; }

        public IEnumerable<ScanEvent> Scan(
            string rootPath,
            ScanOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            RootPath = rootPath;
            Options = options;
            yield return new FileDiscovered(new FileRecord(
                "photo.jpg",
                "photo.jpg",
                ".jpg",
                1,
                DateTime.UnixEpoch,
                DateTime.UnixEpoch,
                DateTime.UnixEpoch,
                FileAttributes.Normal));
        }
    }

    private sealed class StubScanProfileRepository(ScanProfile? profile) : IScanProfileRepository
    {
        public void Save(ScanProfile scanProfile)
        {
            throw new NotSupportedException();
        }

        public ScanProfile? GetByName(string name)
        {
            return profile is not null && string.Equals(profile.Name, name, StringComparison.OrdinalIgnoreCase)
                ? profile
                : null;
        }

        public IReadOnlyList<ScanProfile> List()
        {
            return profile is null ? [] : [profile];
        }
    }

    private sealed class StubScanSessionRepository : IScanSessionRepository
    {
        public void Save(ScanSession session)
        {
            throw new NotSupportedException();
        }

        public ScanSession? Get(Guid scanId)
        {
            throw new NotSupportedException();
        }

        public ScanSession? GetLatest()
        {
            throw new NotSupportedException();
        }

        public IReadOnlyList<ScanSessionSummary> ListRecent(int take)
        {
            throw new NotSupportedException();
        }
    }
}