using Atlasum.Application.Dashboard;
using Atlasum.Core.Inventory;
using Atlasum.Core.Persistence;
using Atlasum.Infrastructure.Persistence;
using System.Diagnostics;

namespace Atlasum.IntegrationTests;

public sealed class ScanGalleryServiceTests
{
    [Fact]
    public void GetGallery_ReturnsNewestBrowserImagesOnly()
    {
        var scanId = Guid.NewGuid();
        var session = new ScanSession(
            scanId,
            Path.GetTempPath(),
            DateTime.UnixEpoch,
            DateTime.UnixEpoch.AddMinutes(1),
            [
                CreateFile("old.jpg", ".jpg", new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc)),
                CreateFile("new.png", ".png", new DateTime(2025, 3, 1, 0, 0, 0, DateTimeKind.Utc)),
                CreateFile("notes.txt", ".txt", new DateTime(2025, 4, 1, 0, 0, 0, DateTimeKind.Utc))
            ],
            []);
        var service = new ScanGalleryService(new StubScanSessionRepository(session));

        var gallery = service.GetGallery(scanId);

        Assert.Equal(scanId, gallery.ScanId);
        Assert.Equal(2, gallery.Items.Count);
        Assert.Equal("new.png", gallery.Items[0].RelativePath);
        Assert.False(gallery.HasMoreItems);
    }

    [Fact]
    public void GetGallery_ReportsWhenMoreImagesExist()
    {
        var scanId = Guid.NewGuid();
        var files = Enumerable.Range(1, 3)
            .Select(index => CreateFile($"photo-{index}.jpg", ".jpg",
                new DateTime(2025, 1, index, 0, 0, 0, DateTimeKind.Utc)))
            .ToArray();
        var session = new ScanSession(
            scanId,
            Path.GetTempPath(),
            DateTime.UnixEpoch,
            DateTime.UnixEpoch.AddMinutes(1),
            files,
            []);
        var service = new ScanGalleryService(new StubScanSessionRepository(session));

        var gallery = service.GetGallery(scanId, itemLimit: 2);

        Assert.Equal(2, gallery.Items.Count);
        Assert.True(gallery.HasMoreItems);
    }

    [Fact]
    public void GetGallery_WithOneHundredThousandMediaItems_ReturnsFirstPageUnderSyntheticBudget()
    {
        var databaseDirectory = CreateTemporaryDirectory();
        var databasePath = Path.Combine(databaseDirectory, "atlasum.db");
        var rootPath = Path.Combine(databaseDirectory, "photos");
        Directory.CreateDirectory(rootPath);

        try
        {
            var repository = new SqliteScanSessionRepository(databasePath);
            var scanId = Guid.NewGuid();
            var timestamp = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            var files = new FileRecord[100_000];
            for (var index = 0; index < files.Length; index++)
            {
                var extension = index % 2 == 0 ? ".jpg" : ".txt";
                var name = $"photo-{index:D6}{extension}";
                files[index] = new FileRecord(
                    name,
                    name,
                    extension,
                    100,
                    timestamp,
                    timestamp.AddSeconds(index),
                    timestamp,
                    FileAttributes.Normal);
            }

            var session = new ScanSession(
                scanId,
                rootPath,
                timestamp,
                timestamp.AddMinutes(1),
                files,
                []);
            repository.Save(session);
            var service = new ScanGalleryService(repository);

            var warmup = service.GetGallery(scanId, itemLimit: 100);
            Assert.Equal(100, warmup.Items.Count);

            var elapsedMilliseconds = new long[5];
            ScanGallery? gallery = null;
            for (var attempt = 0; attempt < elapsedMilliseconds.Length; attempt++)
            {
                var stopwatch = Stopwatch.StartNew();
                gallery = service.GetGallery(scanId, itemLimit: 100);
                stopwatch.Stop();
                elapsedMilliseconds[attempt] = stopwatch.ElapsedMilliseconds;
            }

            Array.Sort(elapsedMilliseconds);
            var medianMilliseconds = elapsedMilliseconds[elapsedMilliseconds.Length / 2];
            Assert.Equal(100, gallery!.Items.Count);
            Assert.True(gallery.HasMoreItems);
            Assert.True(
                medianMilliseconds < 300,
                $"Synthetic median gallery page took {medianMilliseconds} ms; samples: {string.Join(", ", elapsedMilliseconds)}.");

            var secondPage = service.GetGallery(scanId, offset: 100, itemLimit: 100);
            Assert.Equal(100, secondPage.Items.Count);
            Assert.NotEqual(gallery.Items[0].RelativePath, secondPage.Items[0].RelativePath);
        }
        finally
        {
            Directory.Delete(databaseDirectory, recursive: true);
        }
    }

    private static FileRecord CreateFile(string relativePath, string extension, DateTime timestamp)
    {
        return new FileRecord(
            relativePath,
            Path.GetFileName(relativePath),
            extension,
            100,
            timestamp,
            timestamp,
            timestamp,
            FileAttributes.Normal);
    }

    private static string CreateTemporaryDirectory()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            "Atlasum.Tests",
            Guid.NewGuid().ToString("N"));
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
