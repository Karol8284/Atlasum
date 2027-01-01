using Atlasum.Application.Dashboard;
using Atlasum.Core.Inventory;
using Atlasum.Core.Persistence;

namespace Atlasum.IntegrationTests;

public sealed class ScanFileSignatureServiceTests
{
    [Fact]
    public void GetReport_ReturnsBoundedMismatchesForTheSelectedScan()
    {
        var rootPath = CreateTemporaryDirectory();
        var scanId = Guid.NewGuid();
        File.WriteAllBytes(Path.Combine(rootPath, "photo.txt"), [0xFF, 0xD8, 0xFF, 0xE0]);
        File.WriteAllBytes(Path.Combine(rootPath, "notes.txt"), [0x01, 0x02, 0x03, 0x04]);

        try
        {
            var session = new ScanSession(
                scanId,
                rootPath,
                DateTime.UnixEpoch,
                DateTime.UnixEpoch.AddMinutes(1),
                [CreateFile("notes.txt"), CreateFile("photo.txt")],
                []);
            var service = new ScanFileSignatureService(new StubScanSessionRepository(session));

            var report = service.GetReport(scanId, fileLimit: 1, findingLimit: 1);

            Assert.Equal(scanId, report.ScanId);
            Assert.Equal(1, report.InspectedFileCount);
            Assert.True(report.HasMoreFiles);
            Assert.Equal(0, report.KnownContentTypeCount);
            Assert.Empty(report.Mismatches);

            var completeReport = service.GetReport(scanId, fileLimit: 2, findingLimit: 1);

            Assert.Equal(1, completeReport.KnownContentTypeCount);
            var mismatch = Assert.Single(completeReport.Mismatches);
            Assert.Equal("photo.txt", mismatch.RelativePath);
            Assert.Equal(".txt", mismatch.DeclaredExtension);
            Assert.Equal("JPEG image", mismatch.DetectedContentType);
            Assert.Equal(".jpg", mismatch.SuggestedExtension);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact]
    public void GetReport_WhenScanDoesNotExist_RejectsTheRequest()
    {
        var service = new ScanFileSignatureService(new StubScanSessionRepository(null));

        Assert.Throws<InvalidOperationException>(() => service.GetReport(Guid.NewGuid()));
    }

    [Fact]
    public void GetReport_UsesPagedQueriesWithoutLoadingSession()
    {
        var rootPath = CreateTemporaryDirectory();
        var scanId = Guid.NewGuid();
        File.WriteAllBytes(Path.Combine(rootPath, "a.txt"), [1, 2, 3, 4]);
        File.WriteAllBytes(Path.Combine(rootPath, "b.txt"), [1, 2, 3, 4]);
        try
        {
            var repository = new PagedOnlyRepository(
                scanId,
                rootPath,
                [
                    CreateFile("a.txt"),
                    CreateFile("b.txt")
                ]);
            var service = new ScanFileSignatureService(repository);

            var report = service.GetReport(
                scanId,
                fileLimit: 1,
                findingLimit: 1);

            Assert.Equal(1, report.InspectedFileCount);
            Assert.True(report.HasMoreFiles);
            Assert.True(repository.QueriedPage);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    private static FileRecord CreateFile(string relativePath)
    {
        return new FileRecord(
            relativePath,
            Path.GetFileName(relativePath),
            Path.GetExtension(relativePath),
            4,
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

    private sealed class PagedOnlyRepository(
        Guid scanId,
        string rootPath,
        IReadOnlyList<FileRecord> files)
        : IScanSessionRepository, IScanFileQueryRepository
    {
        public bool QueriedPage { get; private set; }

        public void Save(ScanSession session) => throw new NotSupportedException();
        public ScanSession? Get(Guid requestedId) =>
            throw new InvalidOperationException(
                "The paged service must not load the full session.");
        public ScanSession? GetLatest() => throw new NotSupportedException();
        public IReadOnlyList<ScanSessionSummary> ListRecent(int take) =>
            throw new NotSupportedException();

        public ScanSessionSummary? GetSummary(Guid requestedId) =>
            requestedId == scanId
                ? new ScanSessionSummary(
                    scanId,
                    rootPath,
                    DateTime.UnixEpoch,
                    DateTime.UnixEpoch,
                    files.Count,
                    files.Sum(file => file.SizeBytes),
                    0)
                : null;

        public ScanFilePage ListFiles(Guid requestedId, int skip, int take)
        {
            QueriedPage = true;
            return new ScanFilePage(
                files.Skip(skip).Take(take).ToArray(),
                files.Count);
        }

        public ScanMediaPage ListMediaFiles(
            Guid requestedId,
            MediaKind kind,
            int skip,
            int take)
        {
            var filtered = files
                .Where(file => IsKind(file, kind))
                .ToArray();
            return new ScanMediaPage(
                filtered.Skip(skip).Take(take).ToArray(),
                filtered.Length);
        }

        public IReadOnlyList<MediaMonthSummary> ListMediaTimeline(
            Guid requestedId,
            MediaKind kind) =>
            [];

        public FileRecord? GetFile(Guid requestedId, string relativePath) =>
            files.FirstOrDefault(file =>
                string.Equals(
                    file.RelativePath,
                    relativePath,
                    StringComparison.OrdinalIgnoreCase));

        private static bool IsKind(FileRecord file, MediaKind kind)
        {
            var extension = file.Extension.ToLowerInvariant();
            return kind switch
            {
                MediaKind.Photo => extension is ".jpg" or ".jpeg" or ".png" or ".gif" or ".webp",
                MediaKind.Video => extension is ".mp4" or ".mov" or ".mkv" or ".avi" or ".webm",
                MediaKind.All => true,
                _ => false
            };
        }
    }
}