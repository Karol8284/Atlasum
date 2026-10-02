using Atlasum.Application.Dashboard;
using Atlasum.Core.Persistence;
using Atlasum.Core.ScanProfiles;

namespace Atlasum.IntegrationTests;

public sealed class WorkspaceDashboardServiceTests
{
    [Fact]
    public void GetOverview_MapsTheLatestScanRecentHistoryAndProfiles()
    {
        var latestScan = new ScanSessionSummary(
            Guid.NewGuid(),
            @"D:\Archive\Family",
            DateTime.UnixEpoch,
            DateTime.UnixEpoch.AddMinutes(3),
            42,
            1_024,
            1);
        var earlierScan = new ScanSessionSummary(
            Guid.NewGuid(),
            @"D:\Archive\Family",
            DateTime.UnixEpoch.AddDays(-1),
            DateTime.UnixEpoch.AddDays(-1).AddMinutes(2),
            10,
            512,
            0);
        var sessions = new StubScanSessionRepository([latestScan, earlierScan]);
        var profiles = new StubScanProfileRepository(
        [
            new ScanProfile(
                Guid.NewGuid(),
                "Family",
                @"D:\Archive\Family",
                true,
                false,
                5,
                ["cache", "temp"],
                DateTime.UnixEpoch)
        ]);
        var service = new WorkspaceDashboardService(sessions, profiles);

        var overview = service.GetOverview(recentScanLimit: 1);

        Assert.Equal(1, sessions.LastRequestedTake);
        Assert.NotNull(overview.LatestScan);
        Assert.Equal(latestScan.Id, overview.LatestScan.Id);
        var listedScan = Assert.Single(overview.RecentScans);
        Assert.Equal(latestScan.TotalSizeBytes, listedScan.TotalSizeBytes);
        var listedProfile = Assert.Single(overview.ScanProfiles);
        Assert.Equal("Family", listedProfile.Name);
        Assert.True(listedProfile.IncludesHiddenAndSystemFiles);
        Assert.Equal(2, listedProfile.ExcludedDirectoryCount);
    }

    [Fact]
    public void GetOverview_WhenStorageIsEmpty_ReturnsAnEmptyReadOnlyOverview()
    {
        var service = new WorkspaceDashboardService(
            new StubScanSessionRepository([]),
            new StubScanProfileRepository([]));

        var overview = service.GetOverview();

        Assert.Null(overview.LatestScan);
        Assert.Empty(overview.RecentScans);
        Assert.Empty(overview.ScanProfiles);
    }

    [Fact]
    public void GetOverview_WhenRecentScanLimitIsNotPositive_RejectsTheRequest()
    {
        var service = new WorkspaceDashboardService(
            new StubScanSessionRepository([]),
            new StubScanProfileRepository([]));

        Assert.Throws<ArgumentOutOfRangeException>(() => service.GetOverview(0));
    }

    private sealed class StubScanSessionRepository(IReadOnlyList<ScanSessionSummary> sessions) : IScanSessionRepository
    {
        public int LastRequestedTake { get; private set; }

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
            LastRequestedTake = take;
            return sessions.Take(take).ToArray();
        }
    }

    private sealed class StubScanProfileRepository(IReadOnlyList<ScanProfile> profiles) : IScanProfileRepository
    {
        public void Save(ScanProfile profile)
        {
            throw new NotSupportedException();
        }

        public ScanProfile? GetByName(string name)
        {
            throw new NotSupportedException();
        }

        public IReadOnlyList<ScanProfile> List()
        {
            return profiles;
        }
    }
}