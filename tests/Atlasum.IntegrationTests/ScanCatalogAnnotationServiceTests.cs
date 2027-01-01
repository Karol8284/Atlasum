using Atlasum.Application.Dashboard;
using Atlasum.Core.Catalog;
using Atlasum.Core.Inventory;
using Atlasum.Core.Persistence;
using Atlasum.Infrastructure.Persistence;

namespace Atlasum.IntegrationTests;

public sealed class ScanCatalogAnnotationServiceTests
{
    [Fact]
    public void CatalogOperations_PersistMetadataOnlyForAFileFromTheSelectedScan()
    {
        var rootPath = Path.Combine(Path.GetTempPath(), "Atlasum.Tests", Guid.NewGuid().ToString("N"));
        var databasePath = Path.Combine(rootPath, "atlasum.db");
        Directory.CreateDirectory(rootPath);

        try
        {
            var scanId = Guid.NewGuid();
            var session = new ScanSession(
                scanId,
                rootPath,
                DateTime.UnixEpoch,
                DateTime.UnixEpoch.AddMinutes(1),
                [CreateFile("family/photo.jpg"), CreateFile("family/album.pdf")],
                []);
            var service = new ScanCatalogAnnotationService(
                new StubScanSessionRepository(session),
                new PersonalCatalogService(new SqliteCatalogRepository(databasePath)));

            service.SetCategory(scanId, "family/photo.jpg", "Family\\Trips");
            service.SetNote(scanId, "family/photo.jpg", "Northern coast");
            var annotation = service.AddTag(scanId, "family/photo.jpg", "Iceland");
            var withRelation = service.AddRelation(scanId, "family/photo.jpg", "family/album.pdf", "source material");

            Assert.Equal("Family/Trips", annotation.CategoryPath);
            Assert.Equal("Northern coast", annotation.Note);
            Assert.Equal(["Iceland"], annotation.Tags);
            var relation = Assert.Single(withRelation.Relations);
            Assert.Equal("family/album.pdf", relation.TargetRelativePath);
            Assert.Equal("source material", relation.RelationType);
            Assert.Empty(service.RemoveRelation(scanId, "family/photo.jpg", "family/album.pdf", "source material").Relations);
            Assert.Throws<InvalidOperationException>(() => service.GetAnnotation(scanId, "outside.txt"));
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact]
    public void CatalogOperations_UseFileQueryWithoutLoadingSession()
    {
        var rootPath = Path.Combine(
            Path.GetTempPath(),
            "Atlasum.Tests",
            Guid.NewGuid().ToString("N"));
        var databasePath = Path.Combine(rootPath, "atlasum.db");
        Directory.CreateDirectory(rootPath);
        try
        {
            var scanId = Guid.NewGuid();
            var service = new ScanCatalogAnnotationService(
                new PagedOnlyRepository(
                    scanId,
                    rootPath,
                    CreateFile("family/photo.jpg")),
                new PersonalCatalogService(
                    new SqliteCatalogRepository(databasePath)));

            var annotation = service.SetCategory(
                scanId,
                "family/photo.jpg",
                "Family");

            Assert.Equal("Family", annotation.CategoryPath);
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

    private sealed class StubScanSessionRepository(ScanSession session) : IScanSessionRepository
    {
        public void Save(ScanSession scanSession) => throw new NotSupportedException();

        public ScanSession? Get(Guid scanId) => session.Id == scanId ? session : null;

        public ScanSession? GetLatest() => throw new NotSupportedException();

        public IReadOnlyList<ScanSessionSummary> ListRecent(int take) => throw new NotSupportedException();
    }

    private sealed class PagedOnlyRepository(
        Guid scanId,
        string rootPath,
        FileRecord file)
        : IScanSessionRepository, IScanFileQueryRepository
    {
        public void Save(ScanSession session) => throw new NotSupportedException();
        public ScanSession? Get(Guid requestedId) =>
            throw new InvalidOperationException(
                "Paged annotation operations must not load the full session.");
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
                    1,
                    file.SizeBytes,
                    0)
                : null;

        public ScanFilePage ListFiles(Guid requestedId, int skip, int take) =>
            new([file], 1);

        public ScanMediaPage ListMediaFiles(
            Guid requestedId,
            MediaKind kind,
            int skip,
            int take)
        {
            var isMedia = kind switch
            {
                MediaKind.Photo => file.Extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase),
                MediaKind.Video => file.Extension.Equals(".mp4", StringComparison.OrdinalIgnoreCase),
                MediaKind.All => true,
                _ => false
            };
            return isMedia
                ? new ScanMediaPage([file], 1)
                : new ScanMediaPage([], 0);
        }

        public IReadOnlyList<MediaMonthSummary> ListMediaTimeline(
            Guid requestedId,
            MediaKind kind) =>
            [];

        public FileRecord? GetFile(Guid requestedId, string relativePath) =>
            requestedId == scanId &&
            string.Equals(
                file.RelativePath,
                relativePath,
                StringComparison.OrdinalIgnoreCase)
                ? file
                : null;
    }
}