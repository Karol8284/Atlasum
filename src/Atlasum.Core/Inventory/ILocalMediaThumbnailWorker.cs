namespace Atlasum.Core.Inventory;

/// <summary>
/// Generates and caches bounded media thumbnails outside the UI thread.
/// </summary>
public interface ILocalMediaThumbnailWorker
{
    LocalMediaThumbnailStatus Status { get; }

    Task<LocalMediaThumbnailBatchResult> GenerateAsync(
        IReadOnlyList<LocalMediaThumbnailRequest> requests,
        IProgress<LocalMediaThumbnailProgress>? progress = null,
        CancellationToken cancellationToken = default);

    Task<LocalMediaThumbnailResult> GenerateOneAsync(
        LocalMediaThumbnailRequest request,
        CancellationToken cancellationToken = default);

    void Cancel();

    string GetCacheFilePath(LocalMediaThumbnailRequest request);
}

public sealed record LocalMediaThumbnailRequest(
    string SourceFullPath,
    int Width);

public sealed record LocalMediaThumbnailProgress(
    int Processed,
    int Total,
    int Generated,
    int Cached,
    int Failed,
    bool IsCancelled);

public sealed record LocalMediaThumbnailResult(
    string CacheFilePath,
    LocalMediaThumbnailState State,
    string? Error);

public sealed record LocalMediaThumbnailBatchResult(
    int Processed,
    int Total,
    int Generated,
    int Cached,
    int Failed,
    LocalMediaThumbnailBatchState State,
    string? Error);

public sealed record LocalMediaThumbnailStatus(
    bool IsRunning,
    LocalMediaThumbnailBatchState State,
    LocalMediaThumbnailProgress Progress);

public enum LocalMediaThumbnailState
{
    Generated,
    Cached,
    Failed,
    Cancelled
}

public enum LocalMediaThumbnailBatchState
{
    Idle,
    Running,
    Completed,
    Cancelled,
    Failed
}
