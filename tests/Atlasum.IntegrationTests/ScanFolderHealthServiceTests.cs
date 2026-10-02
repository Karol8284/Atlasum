using Atlasum.Application.Dashboard;
using Atlasum.Core.Inventory;
using Atlasum.Core.Persistence;

namespace Atlasum.IntegrationTests;

public sealed class ScanFolderHealthServiceTests
{
    [Fact]
    public void GetReport_ReturnsBoundedReviewOnlyFindingsForTheSelectedScan()
    {
        var scanId = Guid.NewGuid();
        var session = new ScanSession(
            scanId,
            Path.GetTempPath(),
            DateTime.UnixEpoch,
            DateTime.UnixEpoch.AddMinutes(1),
            [CreateFile("~$draft.docx"), CreateFile("one/two/three/four/five/six/seven/eight/nine/deep.txt")],
            []);
        var service = new ScanFolderHealthService(new StubScanSessionRepository(session));

        var report = service.GetReport(scanId, findingLimit: 1);

        Assert.Equal(scanId, report.ScanId);
        Assert.Single(report.Findings);
        Assert.True(report.HasMoreFindings);
    }

    private static FileRecord CreateFile(string relativePath)
    {
        return new FileRecord(relativePath, Path.GetFileName(relativePath), Path.GetExtension(relativePath), 1, DateTime.UnixEpoch, DateTime.UnixEpoch, DateTime.UnixEpoch, FileAttributes.Normal);
    }

    private sealed class StubScanSessionRepository(ScanSession session) : IScanSessionRepository
    {
        public void Save(ScanSession scanSession) => throw new NotSupportedException();
        public ScanSession? Get(Guid scanId) => session.Id == scanId ? session : null;
        public ScanSession? GetLatest() => throw new NotSupportedException();
        public IReadOnlyList<ScanSessionSummary> ListRecent(int take) => throw new NotSupportedException();
    }
}