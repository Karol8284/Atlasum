using System.Security.Cryptography;
using System.Text;
using Atlasum.Application.Dashboard;
using Atlasum.Core.Inventory;

namespace Atlasum.Infrastructure.FileSystem;

/// <summary>
/// Generates thumbnail JPEGs in a private cache with cancellation and source invalidation.
/// </summary>
public sealed class LocalMediaThumbnailWorker : ILocalMediaThumbnailWorker, IDisposable
{
    private readonly SemaphoreSlim _runGate = new(1, 1);
    private readonly IGalleryThumbnailProvider _thumbnailProvider;
    private readonly string _cacheDirectory;
    private readonly object _statusLock = new();
    private CancellationTokenSource? _runCancellation;
    private LocalMediaThumbnailStatus _status = new(
        false,
        LocalMediaThumbnailBatchState.Idle,
        new LocalMediaThumbnailProgress(0, 0, 0, 0, 0, false));

    public LocalMediaThumbnailWorker(
        IGalleryThumbnailProvider thumbnailProvider,
        string? cacheDirectory = null)
    {
        _thumbnailProvider = thumbnailProvider ?? throw new ArgumentNullException(nameof(thumbnailProvider));
        _cacheDirectory = string.IsNullOrWhiteSpace(cacheDirectory)
            ? GetDefaultCacheDirectory()
            : Path.GetFullPath(cacheDirectory);
        Directory.CreateDirectory(_cacheDirectory);
        CleanupTemporaryFiles();
    }

    public LocalMediaThumbnailStatus Status
    {
        get
        {
            lock (_statusLock)
            {
                return _status;
            }
        }
    }

    public async Task<LocalMediaThumbnailBatchResult> GenerateAsync(
        IReadOnlyList<LocalMediaThumbnailRequest> requests,
        IProgress<LocalMediaThumbnailProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(requests);

        try
        {
            await _runGate.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            var cancelledProgress = new LocalMediaThumbnailProgress(0, requests.Count, 0, 0, 0, true);
            SetStatus(false, LocalMediaThumbnailBatchState.Cancelled, cancelledProgress);
            progress?.Report(cancelledProgress);
            return new LocalMediaThumbnailBatchResult(
                0,
                requests.Count,
                0,
                0,
                0,
                LocalMediaThumbnailBatchState.Cancelled,
                "Thumbnail generation was cancelled.");
        }
        _runCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var runToken = _runCancellation.Token;
        var total = requests.Count;
        var generated = 0;
        var cached = 0;
        var failed = 0;
        var processed = 0;

        SetStatus(true, LocalMediaThumbnailBatchState.Running,
            new LocalMediaThumbnailProgress(0, total, 0, 0, 0, false));
        progress?.Report(new LocalMediaThumbnailProgress(0, total, 0, 0, 0, false));

        try
        {
            foreach (var request in requests)
            {
                runToken.ThrowIfCancellationRequested();
                var result = await GenerateOneInternalAsync(request, runToken);
                processed++;

                if (result.State == LocalMediaThumbnailState.Generated)
                {
                    generated++;
                }
                else if (result.State == LocalMediaThumbnailState.Cached)
                {
                    cached++;
                }
                else if (result.State == LocalMediaThumbnailState.Failed)
                {
                    failed++;
                }

                var snapshot = new LocalMediaThumbnailProgress(
                    processed,
                    total,
                    generated,
                    cached,
                    failed,
                    false);
                SetStatus(true, LocalMediaThumbnailBatchState.Running, snapshot);
                progress?.Report(snapshot);
            }

            var completed = new LocalMediaThumbnailBatchResult(
                processed,
                total,
                generated,
                cached,
                failed,
                LocalMediaThumbnailBatchState.Completed,
                null);
            SetStatus(false, LocalMediaThumbnailBatchState.Completed,
                new LocalMediaThumbnailProgress(processed, total, generated, cached, failed, false));
            return completed;
        }
        catch (OperationCanceledException)
        {
            var snapshot = new LocalMediaThumbnailProgress(
                processed,
                total,
                generated,
                cached,
                failed,
                true);
            SetStatus(false, LocalMediaThumbnailBatchState.Cancelled, snapshot);
            progress?.Report(snapshot);
            return new LocalMediaThumbnailBatchResult(
                processed,
                total,
                generated,
                cached,
                failed,
                LocalMediaThumbnailBatchState.Cancelled,
                "Thumbnail generation was cancelled.");
        }
        catch (Exception exception)
        {
            var snapshot = new LocalMediaThumbnailProgress(
                processed,
                total,
                generated,
                cached,
                failed,
                false);
            SetStatus(false, LocalMediaThumbnailBatchState.Failed, snapshot);
            progress?.Report(snapshot);
            return new LocalMediaThumbnailBatchResult(
                processed,
                total,
                generated,
                cached,
                failed,
                LocalMediaThumbnailBatchState.Failed,
                exception.Message);
        }
        finally
        {
            _runCancellation?.Dispose();
            _runCancellation = null;
            _runGate.Release();
        }
    }

    public async Task<LocalMediaThumbnailResult> GenerateOneAsync(
        LocalMediaThumbnailRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await _runGate.WaitAsync(cancellationToken);
        try
        {
            return await GenerateOneInternalAsync(request, cancellationToken);
        }
        finally
        {
            _runGate.Release();
        }
    }

    public void Cancel()
    {
        lock (_statusLock)
        {
            if (!_status.IsRunning)
            {
                return;
            }
        }

        try
        {
            _runCancellation?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    public string GetCacheFilePath(LocalMediaThumbnailRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var cacheKey = GetCacheIdentity(request);
        return Path.Combine(_cacheDirectory, cacheKey + ".jpg");
    }

    private async Task<LocalMediaThumbnailResult> GenerateOneInternalAsync(
        LocalMediaThumbnailRequest request,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(request.SourceFullPath);

        if (!File.Exists(request.SourceFullPath))
        {
            return new LocalMediaThumbnailResult(string.Empty, LocalMediaThumbnailState.Failed,
                "Source image no longer exists.");
        }

        var cacheFilePath = GetCacheFilePath(request);
        if (File.Exists(cacheFilePath))
        {
            return new LocalMediaThumbnailResult(cacheFilePath, LocalMediaThumbnailState.Cached, null);
        }

        await RemoveInvalidatedCacheFilesAsync(request, cancellationToken);

        var temporaryPath = cacheFilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var thumbnail = await Task.Run(
                () => _thumbnailProvider.CreateThumbnail(request.SourceFullPath, request.Width),
                cancellationToken);
            if (thumbnail is null)
            {
                return new LocalMediaThumbnailResult(string.Empty, LocalMediaThumbnailState.Failed,
                    "The source image could not be decoded.");
            }

            await using (var stream = new FileStream(
                temporaryPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None))
            {
                await stream.WriteAsync(thumbnail.Content, cancellationToken);
                await stream.FlushAsync(cancellationToken);
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporaryPath, cacheFilePath, overwrite: false);
            return new LocalMediaThumbnailResult(cacheFilePath, LocalMediaThumbnailState.Generated, null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (
            exception is IOException
            or UnauthorizedAccessException)
        {
            return new LocalMediaThumbnailResult(string.Empty, LocalMediaThumbnailState.Failed,
                exception.Message);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                try
                {
                    File.Delete(temporaryPath);
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }
    }

    private Task RemoveInvalidatedCacheFilesAsync(
        LocalMediaThumbnailRequest request,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var sourceIdentity = GetSourceIdentity(request.SourceFullPath);
        foreach (var cacheFile in Directory.EnumerateFiles(_cacheDirectory,
                     sourceIdentity + "_*.jpg"))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!string.Equals(cacheFile, GetCacheFilePath(request), StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    File.Delete(cacheFile);
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }
        return Task.CompletedTask;
    }

    private string GetCacheIdentity(LocalMediaThumbnailRequest request)
    {
        var sourceIdentity = GetSourceIdentity(request.SourceFullPath);
        var fileInfo = new FileInfo(request.SourceFullPath);
        var fileState = fileInfo.Exists
            ? $"{fileInfo.Length}:{fileInfo.LastWriteTimeUtc.Ticks}:{request.Width}"
            : $"missing:{request.Width}";
        var stateHash = Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(fileState))).ToLowerInvariant()[..12];
        return sourceIdentity + "_" + stateHash;
    }

    private static string GetSourceIdentity(string sourceFullPath)
    {
        var fullPath = Path.GetFullPath(sourceFullPath);
        return Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(fullPath.ToUpperInvariant()))).ToLowerInvariant()[..20];
    }

    private void CleanupTemporaryFiles()
    {
        foreach (var temporaryFile in Directory.EnumerateFiles(_cacheDirectory, "*.tmp"))
        {
            try
            {
                File.Delete(temporaryFile);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private void SetStatus(
        bool isRunning,
        LocalMediaThumbnailBatchState state,
        LocalMediaThumbnailProgress progress)
    {
        lock (_statusLock)
        {
            _status = new LocalMediaThumbnailStatus(isRunning, state, progress);
        }
    }

    private static string GetDefaultCacheDirectory()
    {
        var localApplicationData = Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData);
        var basePath = string.IsNullOrWhiteSpace(localApplicationData)
            ? Path.GetTempPath()
            : localApplicationData;
        return Path.Combine(basePath, "Atlasum", "Thumbnails");
    }

    public void Dispose()
    {
        Cancel();
        _runGate.Dispose();
        _runCancellation?.Dispose();
    }
}
