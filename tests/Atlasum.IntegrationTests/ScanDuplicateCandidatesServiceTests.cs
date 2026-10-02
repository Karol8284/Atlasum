using Atlasum.Application.Dashboard;
using Atlasum.Core.Inventory;
using Atlasum.Core.Persistence;

namespace Atlasum.IntegrationTests;

public sealed class ScanDuplicateCandidatesServiceTests
{
    [Fact]
    public void GetCandidates_ReturnsBoundedUnverifiedGroupsForTheSelectedScan()
    {
        var scanId = Guid.NewGuid();
        var session = new ScanSession(
            scanId,
            Path.GetTempPath(),
            DateTime.UnixEpoch,
            DateTime.UnixEpoch.AddMinutes(1),
            [
                CreateFile("a.jpg", ".jpg", 10),
                CreateFile("b.jpg", ".jpg", 10),
                CreateFile("c.jpg", ".jpg", 10),
                CreateFile("one.zip", ".zip", 20),
                CreateFile("two.zip", ".zip", 20)
            ],
            []);
        var service = new ScanDuplicateCandidatesService(new StubScanSessionRepository(session));

        var candidates = service.GetCandidates(scanId, groupLimit: 1, fileLimit: 2);

        Assert.Equal(scanId, candidates.ScanId);
        Assert.True(candidates.HasMoreGroups);
        var group = Assert.Single(candidates.Groups);
        Assert.Equal(".jpg", group.Extension);
        Assert.Equal(20, group.ReclaimableBytesIfOneCopyIsKept);
        Assert.Equal(3, group.FileCount);
        Assert.Equal(["a.jpg", "b.jpg"], group.RelativePaths);
        Assert.True(group.HasMoreFiles);
    }

    [Fact]
    public void GetCandidates_WhenScanDoesNotExist_RejectsTheRequest()
    {
        var service = new ScanDuplicateCandidatesService(new StubScanSessionRepository(null));

        Assert.Throws<InvalidOperationException>(() => service.GetCandidates(Guid.NewGuid()));
    }

    private static FileRecord CreateFile(string relativePath, string extension, long sizeBytes)
    {
        return new FileRecord(
            relativePath,
            Path.GetFileName(relativePath),
            extension,
            sizeBytes,
            DateTime.UnixEpoch,
            DateTime.UnixEpoch,
            DateTime.UnixEpoch,
            FileAttributes.Normal);
    }

    private sealed class StubScanSessionRepository(ScanSession? session) : IScanSessionRepository
    {
        public void Save(ScanSession scanSession)
        {
            throw new NotSupportedException();
        }

        public ScanSession? Get(Guid scanId)
        {
            return session?.Id == scanId ? session : null;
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