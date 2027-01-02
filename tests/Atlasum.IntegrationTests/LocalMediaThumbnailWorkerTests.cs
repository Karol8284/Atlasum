using Atlasum.Application.Dashboard;
using Atlasum.Core.Inventory;
using Atlasum.Infrastructure.FileSystem;
using Atlasum.Infrastructure.Gallery;
using System.Security.Cryptography;
using SkiaSharp;

namespace Atlasum.IntegrationTests;

public sealed class LocalMediaThumbnailWorkerTests
{
    [Fact]
    public async Task GenerateAsync_CachesAndReportsGeneratedThenCached()
    {
        var tempDirectory = CreateTemporaryDirectory();
        var cacheDirectory = Path.Combine(tempDirectory, "cache");
        var sourcePath = Path.Combine(tempDirectory, "photo.jpg");
        await File.WriteAllBytesAsync(sourcePath, [1, 2, 3]);
        var provider = new FakeThumbnailProvider();
        using var worker = new LocalMediaThumbnailWorker(provider, cacheDirectory);
        var request = new LocalMediaThumbnailRequest(sourcePath, 320);

        var first = await worker.GenerateAsync([request]);
        var second = await worker.GenerateAsync([request]);

        Assert.Equal(LocalMediaThumbnailBatchState.Completed, first.State);
        Assert.Equal(1, first.Generated);
        Assert.Equal(0, first.Cached);
        Assert.Equal(LocalMediaThumbnailBatchState.Completed, second.State);
        Assert.Equal(0, second.Generated);
        Assert.Equal(1, second.Cached);
        Assert.Equal(1, provider.CallCount);
        Assert.True(File.Exists(worker.GetCacheFilePath(request)));
    }

    [Fact]
    public async Task GenerateAsync_InvalidatesCacheWhenSourceChanges()
    {
        var tempDirectory = CreateTemporaryDirectory();
        var cacheDirectory = Path.Combine(tempDirectory, "cache");
        var sourcePath = Path.Combine(tempDirectory, "photo.jpg");
        await File.WriteAllBytesAsync(sourcePath, [1, 2, 3]);
        var provider = new FakeThumbnailProvider();
        using var worker = new LocalMediaThumbnailWorker(provider, cacheDirectory);
        var request = new LocalMediaThumbnailRequest(sourcePath, 320);

        var first = await worker.GenerateAsync([request]);
        var firstCachePath = worker.GetCacheFilePath(request);
        await File.WriteAllBytesAsync(sourcePath, [1, 2, 3, 4]);
        File.SetLastWriteTimeUtc(sourcePath, File.GetLastWriteTimeUtc(sourcePath).AddSeconds(2));
        var second = await worker.GenerateAsync([request]);

        Assert.Equal(1, first.Generated);
        Assert.Equal(1, second.Generated);
        Assert.Equal(2, provider.CallCount);
        Assert.False(File.Exists(firstCachePath));
        Assert.True(File.Exists(worker.GetCacheFilePath(request)));
    }

    [Fact]
    public async Task GenerateAsync_RemovesTemporaryFilesAndReportsProgress()
    {
        var tempDirectory = CreateTemporaryDirectory();
        var cacheDirectory = Path.Combine(tempDirectory, "cache");
        Directory.CreateDirectory(cacheDirectory);
        var staleTemporaryPath = Path.Combine(cacheDirectory, "stale.tmp");
        await File.WriteAllTextAsync(staleTemporaryPath, "stale");
        var sourcePath = Path.Combine(tempDirectory, "photo.jpg");
        await File.WriteAllBytesAsync(sourcePath, [1, 2, 3]);
        using var worker = new LocalMediaThumbnailWorker(
            new FakeThumbnailProvider(),
            cacheDirectory);
        var progress = new ProgressSnapshot();

        var result = await worker.GenerateAsync(
            [new LocalMediaThumbnailRequest(sourcePath, 320)],
            progress);

        Assert.Equal(LocalMediaThumbnailBatchState.Completed, result.State);
        Assert.Equal(1, result.Processed);
        Assert.True(progress.Snapshot is not null);
        Assert.False(File.Exists(staleTemporaryPath));
    }

    [Fact]
    public async Task GenerateAsync_WhenPreCancelled_ReportsCancelled()
    {
        var tempDirectory = CreateTemporaryDirectory();
        var sourcePath = Path.Combine(tempDirectory, "photo.jpg");
        await File.WriteAllBytesAsync(sourcePath, [1, 2, 3]);
        using var worker = new LocalMediaThumbnailWorker(
            new FakeThumbnailProvider(),
            Path.Combine(tempDirectory, "cache"));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var result = await worker.GenerateAsync(
            [new LocalMediaThumbnailRequest(sourcePath, 320)],
            cancellationToken: cancellation.Token);

        Assert.Equal(LocalMediaThumbnailBatchState.Cancelled, result.State);
        Assert.True(result.Processed == 0);
    }

    [Fact]
    public async Task GenerateAsync_WhenSourceFails_ReportsFailedItem()
    {
        var tempDirectory = CreateTemporaryDirectory();
        using var worker = new LocalMediaThumbnailWorker(
            new FakeThumbnailProvider(),
            Path.Combine(tempDirectory, "cache"));

        var result = await worker.GenerateAsync(
            [new LocalMediaThumbnailRequest(
                Path.Combine(tempDirectory, "missing.jpg"),
                320)]);

        Assert.Equal(LocalMediaThumbnailBatchState.Completed, result.State);
        Assert.Equal(1, result.Failed);
        Assert.Equal(1, result.Processed);
    }

    [Fact]
    public async Task Cancel_StopsActiveBatchWithCancelledStatus()
    {
        var tempDirectory = CreateTemporaryDirectory();
        var cacheDirectory = Path.Combine(tempDirectory, "cache");
        var provider = new FakeThumbnailProvider(delayMilliseconds: 50);
        using var worker = new LocalMediaThumbnailWorker(provider, cacheDirectory);
        var requests = Enumerable.Range(1, 2)
            .Select(index =>
            {
                var sourcePath = Path.Combine(tempDirectory, $"photo-{index}.jpg");
                File.WriteAllBytes(sourcePath, [1, 2, 3]);
                return new LocalMediaThumbnailRequest(sourcePath, 320);
            })
            .ToArray();

        var runTask = worker.GenerateAsync(requests);
        await Task.Delay(10);
        worker.Cancel();
        var result = await runTask;

        Assert.Equal(LocalMediaThumbnailBatchState.Cancelled, result.State);
        Assert.True(result.Processed < 2);
    }

    [Fact]
    public async Task ExifAndThumbnailGeneration_DoNotModifySource()
    {
        var tempDirectory = CreateTemporaryDirectory();
        var sourcePath = Path.Combine(tempDirectory, "integrity.png");
        using (var bitmap = new SKBitmap(16, 12))
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.ForestGreen);
            using var image = SKImage.FromBitmap(bitmap);
            using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
            await using var stream = File.Create(sourcePath);
            encoded.SaveTo(stream);
        }

        var beforeHash = await ComputeSha256Async(sourcePath);
        var metadataProvider = new MetadataExtractorGalleryMetadataProvider();
        var thumbnailProvider = new LocalGalleryThumbnailProvider();
        _ = metadataProvider.Read(sourcePath);
        var thumbnail = thumbnailProvider.CreateThumbnail(sourcePath, 320);
        var afterHash = await ComputeSha256Async(sourcePath);

        Assert.NotNull(thumbnail);
        Assert.Equal(beforeHash, afterHash);
    }

    private sealed class FakeThumbnailProvider : IGalleryThumbnailProvider
    {
        private readonly int _delayMilliseconds;

        public FakeThumbnailProvider(int delayMilliseconds = 0)
        {
            _delayMilliseconds = delayMilliseconds;
        }

        public int CallCount { get; private set; }

        public GalleryThumbnailResult? CreateThumbnail(string fullPath, int width)
        {
            CallCount++;
            if (_delayMilliseconds > 0)
            {
                Thread.Sleep(_delayMilliseconds);
            }
            return new GalleryThumbnailResult([1, 2, 3], "image/jpeg");
        }
    }

    private sealed class ProgressSnapshot : IProgress<LocalMediaThumbnailProgress>
    {
        public LocalMediaThumbnailProgress? Snapshot { get; private set; }

        public void Report(LocalMediaThumbnailProgress value)
        {
            Snapshot = value;
        }
    }

    private static async Task<string> ComputeSha256Async(string path)
    {
        await using var stream = File.OpenRead(path);
        var hash = await SHA256.HashDataAsync(stream);
        return Convert.ToHexString(hash);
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
}
