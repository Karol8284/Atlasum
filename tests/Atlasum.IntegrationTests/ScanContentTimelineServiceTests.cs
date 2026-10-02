using Atlasum.Application.Dashboard;
using Atlasum.Core.Inventory;
using Atlasum.Core.Persistence;

namespace Atlasum.IntegrationTests;

public sealed class ScanContentTimelineServiceTests
{
    [Fact]
    public void GetTimeline_ReturnsNewestBoundedMonthlyModificationSummaries()
    {
        var scanId = Guid.NewGuid();
        var session = new ScanSession(
            scanId,
            Path.GetTempPath(),
            DateTime.UnixEpoch,
            DateTime.UnixEpoch.AddMinutes(1),
            [
                CreateFile("old.txt", new DateTime(2025, 1, 10, 0, 0, 0, DateTimeKind.Utc), 5),
                CreateFile("new-a.txt", new DateTime(2025, 3, 2, 0, 0, 0, DateTimeKind.Utc), 10),
                CreateFile("new-b.txt", new DateTime(2025, 3, 18, 0, 0, 0, DateTimeKind.Utc), 20)
            ],
            []);
        var service = new ScanContentTimelineService(new StubScanSessionRepository(session));

        var timeline = service.GetTimeline(scanId, monthLimit: 1);

        Assert.Equal(scanId, timeline.ScanId);
        var entry = Assert.Single(timeline.Entries);
        Assert.Equal(new DateOnly(2025, 3, 1), entry.Month);
        Assert.Equal(2, entry.FileCount);
        Assert.Equal(30, entry.TotalSizeBytes);
        Assert.True(timeline.HasMoreEntries);
    }

    private static FileRecord CreateFile(string relativePath, DateTime lastWriteTimeUtc, long sizeBytes)
    {
        return new FileRecord(relativePath, Path.GetFileName(relativePath), ".txt", sizeBytes, lastWriteTimeUtc, lastWriteTimeUtc, lastWriteTimeUtc, FileAttributes.Normal);
    }

    private sealed class StubScanSessionRepository(ScanSession session) : IScanSessionRepository
    {
        public void Save(ScanSession scanSession) => throw new NotSupportedException();
        public ScanSession? Get(Guid scanId) => session.Id == scanId ? session : null;
        public ScanSession? GetLatest() => throw new NotSupportedException();
        public IReadOnlyList<ScanSessionSummary> ListRecent(int take) => throw new NotSupportedException();
    }
}