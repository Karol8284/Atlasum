using Atlasum.Core.GoogleDrive;

namespace Atlasum.Application.GoogleDrive;

/// <summary>
/// Coordinates metadata-only Drive OAuth, browsing and bounded indexing.
/// </summary>
public sealed class GoogleDriveWorkspaceService
{
    private readonly IGoogleDriveProvider _provider;
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Creates the read-only Drive use case over an infrastructure provider.
    /// </summary>
    public GoogleDriveWorkspaceService(
        IGoogleDriveProvider provider,
        TimeProvider? timeProvider = null)
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>
    /// Gets the current configuration and process-local connection state.
    /// </summary>
    public GoogleDriveConnectionState GetConnectionState() => _provider.GetConnectionState();

    /// <summary>
    /// Starts OAuth authorization.
    /// </summary>
    public GoogleDriveAuthorizationRequest BeginAuthorization() => _provider.BeginAuthorization();

    /// <summary>
    /// Completes OAuth authorization after validating the provider-owned state.
    /// </summary>
    public Task CompleteAuthorizationAsync(
        string state,
        string code,
        CancellationToken cancellationToken = default) =>
        _provider.CompleteAuthorizationAsync(state, code, cancellationToken);

    /// <summary>
    /// Clears OAuth credentials from the current Atlasum process.
    /// </summary>
    public Task DisconnectAsync(CancellationToken cancellationToken = default) =>
        _provider.DisconnectAsync(cancellationToken);

    /// <summary>
    /// Lists one metadata-only directory page.
    /// </summary>
    public Task<GoogleDriveDirectoryPage> ListDirectoryAsync(
        string parentId,
        string? pageToken = null,
        int pageSize = 100,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(parentId);
        if (pageSize is < 1 or > 1000)
        {
            throw new ArgumentOutOfRangeException(nameof(pageSize), "Drive page size must be between 1 and 1000.");
        }

        return _provider.ListDirectoryAsync(parentId, pageToken, pageSize, cancellationToken);
    }

    /// <summary>
    /// Downloads one bounded, explicitly requested Drive media preview.
    /// </summary>
    public Task<GoogleDrivePreviewContent> PreviewAsync(
        string fileId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileId);
        return _provider.PreviewAsync(fileId, cancellationToken);
    }

    /// <summary>
    /// Recursively indexes metadata without downloading file content or modifying Drive.
    /// </summary>
    public async Task<GoogleDriveScanResult> ScanAsync(
        GoogleDriveScanRequest request,
        IProgress<GoogleDriveScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.FolderId);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.FolderName);
        if (request.MaxDepth is < 0 or > 20)
        {
            throw new ArgumentOutOfRangeException(nameof(request.MaxDepth), "Drive scan depth must be between 0 and 20.");
        }

        if (request.MaxItems is < 1 or > 100_000)
        {
            throw new ArgumentOutOfRangeException(nameof(request.MaxItems), "Drive scan item limit must be between 1 and 100000.");
        }

        var startedAtUtc = _timeProvider.GetUtcNow().UtcDateTime;
        var queue = new Queue<(string Id, string Name, int Depth)>();
        queue.Enqueue((request.FolderId, request.FolderName, 0));
        var files = new List<GoogleDriveItem>();
        var errors = new List<GoogleDriveScanError>();
        var folderCount = 0;
        var processedCount = 0;
        var currentDepth = 0;

        while (queue.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (folderId, folderName, depth) = queue.Dequeue();
            currentDepth = depth;
            folderCount++;
            progress?.Report(new GoogleDriveScanProgress(
                processedCount,
                files.Count,
                folderCount,
                currentDepth));

            string? pageToken = null;
            do
            {
                GoogleDriveDirectoryPage page;
                try
                {
                    page = await _provider.ListDirectoryAsync(
                        folderId,
                        pageToken,
                        pageSize: 1000,
                        cancellationToken).ConfigureAwait(false);
                }
                catch (GoogleDriveException exception)
                {
                    errors.Add(new GoogleDriveScanError(folderId, folderName, exception.Message));
                    break;
                }

                foreach (var item in page.Items)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    processedCount++;
                    if (processedCount > request.MaxItems)
                    {
                        errors.Add(new GoogleDriveScanError(
                            item.Id,
                            item.Name,
                            $"The metadata scan stopped at the configured limit of {request.MaxItems} items."));
                        pageToken = null;
                        break;
                    }

                    if (item.IsFolder)
                    {
                        if (depth < request.MaxDepth)
                        {
                            queue.Enqueue((item.Id, item.Name, depth + 1));
                        }
                    }
                    else
                    {
                        files.Add(item);
                    }

                    progress?.Report(new GoogleDriveScanProgress(
                        processedCount,
                        files.Count,
                        folderCount,
                        currentDepth));
                }

                pageToken = processedCount > request.MaxItems ? null : page.NextPageToken;
            } while (!string.IsNullOrWhiteSpace(pageToken));

            if (processedCount > request.MaxItems)
            {
                break;
            }
        }

        var completedAtUtc = _timeProvider.GetUtcNow().UtcDateTime;
        return new GoogleDriveScanResult(
            Guid.NewGuid(),
            request.FolderId,
            request.FolderName,
            startedAtUtc,
            completedAtUtc,
            folderCount,
            files,
            files.Sum(file => file.SizeBytes ?? 0),
            errors);
    }
}
