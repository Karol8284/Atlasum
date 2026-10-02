using Atlasum.Application.Dashboard;
using Atlasum.Core.Inventory;
using Atlasum.Core.Persistence;

namespace Atlasum.IntegrationTests;

public sealed class ScanDetailsServiceTests
{
    [Fact]
    public void GetDetails_BuildsBoundedReportProjectionsForTheSelectedScan()
    {
        var scanId = Guid.NewGuid();
        var session = new ScanSession(
            scanId,
            Path.GetTempPath(),
            DateTime.UnixEpoch,
            DateTime.UnixEpoch.AddMinutes(1),
            [
                CreateFile("archive.zip", 100),
                CreateFile("photo.jpg", 40),
                CreateFile("notes.txt", 10)
            ],
            [
                new ScanError("restricted", "UnauthorizedAccessException", "Access denied."),
                new ScanError("broken", "IOException", "Read failed.")
            ]);
        var service = new ScanDetailsService(new StubScanSessionRepository(session));

        var details = service.GetDetails(scanId, itemLimit: 1);

        Assert.Equal(scanId, details.ScanId);
        Assert.Equal(3, details.FileCount);
        var extension = Assert.Single(details.Extensions);
        Assert.Equal(".zip", extension.Extension);
        var largestFile = Assert.Single(details.LargestFiles);
        Assert.Equal("archive.zip", largestFile.RelativePath);
        var error = Assert.Single(details.Errors);
        Assert.Equal("UnauthorizedAccessException", error.ErrorType);
        Assert.True(details.HasMoreErrors);
    }

    [Fact]
    public void GetDetails_WhenScanDoesNotExist_RejectsTheRequest()
    {
        var service = new ScanDetailsService(new StubScanSessionRepository(null));

        Assert.Throws<InvalidOperationException>(() => service.GetDetails(Guid.NewGuid()));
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