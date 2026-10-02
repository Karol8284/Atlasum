using Atlasum.Application.Dashboard;
using Atlasum.Core.Analysis;
using Atlasum.Core.Inventory;
using Atlasum.Core.Persistence;

namespace Atlasum.IntegrationTests;

public sealed class ScanRecommendationServiceTests
{
    [Fact]
    public void GetReport_CombinesAnalyzersWithProvenanceAndBoundsResults()
    {
        var scanId = Guid.NewGuid();
        var deepPath = string.Join('/', Enumerable.Repeat("nested", 9)) + "/deep.txt";
        var session = new ScanSession(
            scanId,
            Path.GetTempPath(),
            DateTime.UnixEpoch,
            DateTime.UnixEpoch.AddMinutes(1),
            [
                CreateFile("family/photo.jpg"),
                CreateFile("~$draft.docx"),
                CreateFile(deepPath)
            ],
            []);
        var service = new ScanRecommendationService(new StubScanSessionRepository(session));

        var report = service.GetReport(scanId, recommendationLimit: 2);

        Assert.Equal(scanId, report.ScanId);
        Assert.Equal(2, report.Recommendations.Count);
        Assert.True(report.HasMoreRecommendations);
        Assert.All(report.Recommendations, recommendation =>
        {
            Assert.Equal("CompletedScan", recommendation.Source);
            Assert.Equal(AnalysisRecommendationStatus.New, recommendation.Status);
            Assert.False(string.IsNullOrWhiteSpace(recommendation.RuleOwner));
            Assert.False(string.IsNullOrWhiteSpace(recommendation.AnalyzerVersion));
        });
        Assert.Contains(report.Recommendations, recommendation => recommendation.RuleOwner == "FolderHealthAnalyzer");
    }

    [Fact]
    public void GetPreview_ReturnsRelativePathProposalsWithoutCreatingAnOperation()
    {
        var scanId = Guid.NewGuid();
        var session = new ScanSession(
            scanId,
            Path.Combine(Path.GetTempPath(), "atlasum-preview"),
            DateTime.UnixEpoch,
            DateTime.UnixEpoch.AddMinutes(1),
            [CreateFile("inbox/photo.jpg")],
            []);
        var service = new ScanOrganizationPreviewService(new StubScanSessionRepository(session));

        var report = service.GetPreview(scanId);

        var proposal = Assert.Single(report.Preview.Items);
        Assert.Equal(scanId, report.ScanId);
        Assert.Equal(Path.Combine("inbox", "photo.jpg"), proposal.SourceRelativePath);
        Assert.Equal(Path.Combine("Media", "Images", "photo.jpg"), proposal.DestinationRelativePath);
    }

    private static FileRecord CreateFile(string relativePath)
    {
        return new FileRecord(
            relativePath,
            Path.GetFileName(relativePath),
            Path.GetExtension(relativePath),
            1,
            DateTime.UnixEpoch,
            DateTime.UnixEpoch,
            DateTime.UnixEpoch,
            FileAttributes.Normal);
    }

    private sealed class StubScanSessionRepository(ScanSession session) : IScanSessionRepository
    {
        public void Save(ScanSession scanSession) => throw new NotSupportedException();
        public ScanSession? Get(Guid scanId) => session.Id == scanId ? session : null;
        public ScanSession? GetLatest() => throw new NotSupportedException();
        public IReadOnlyList<ScanSessionSummary> ListRecent(int take) => throw new NotSupportedException();
    }
}