using Atlasum.Application.Dashboard;
using Atlasum.Core.Inventory;
using Atlasum.Core.Persistence;

namespace Atlasum.IntegrationTests;

public sealed class ScanDuplicateVerificationServiceTests
{
    [Fact]
    public void Verify_ConfirmsOnlyEqualContentFromBoundedCandidateGroups()
    {
        var rootPath = CreateTemporaryDirectory();
        var scanId = Guid.NewGuid();
        File.WriteAllText(Path.Combine(rootPath, "one.txt"), "same");
        File.WriteAllText(Path.Combine(rootPath, "two.txt"), "same");
        File.WriteAllText(Path.Combine(rootPath, "different.txt"), "diff");

        try
        {
            var session = new ScanSession(
                scanId,
                rootPath,
                DateTime.UnixEpoch,
                DateTime.UnixEpoch.AddMinutes(1),
                [CreateFile("one.txt"), CreateFile("two.txt"), CreateFile("different.txt")],
                []);
            var service = new ScanDuplicateVerificationService(new StubScanSessionRepository(session));

            var report = service.Verify(scanId, candidateGroupLimit: 1, fileLimit: 1);

            Assert.Equal(scanId, report.ScanId);
            Assert.Equal(1, report.VerifiedCandidateGroupCount);
            var group = Assert.Single(report.Groups);
            Assert.Equal(2, group.FileCount);
            Assert.Equal(["one.txt"], group.RelativePaths);
            Assert.True(group.HasMoreFiles);
            Assert.Equal(4, group.ReclaimableBytesIfOneCopyIsKept);
            Assert.Empty(report.Errors);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    private static FileRecord CreateFile(string relativePath)
    {
        return new FileRecord(relativePath, relativePath, ".txt", 4, DateTime.UnixEpoch, DateTime.UnixEpoch, DateTime.UnixEpoch, FileAttributes.Normal);
    }

    private static string CreateTemporaryDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "Atlasum.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private sealed class StubScanSessionRepository(ScanSession session) : IScanSessionRepository
    {
        public void Save(ScanSession scanSession) => throw new NotSupportedException();
        public ScanSession? Get(Guid scanId) => session.Id == scanId ? session : null;
        public ScanSession? GetLatest() => throw new NotSupportedException();
        public IReadOnlyList<ScanSessionSummary> ListRecent(int take) => throw new NotSupportedException();
    }
}