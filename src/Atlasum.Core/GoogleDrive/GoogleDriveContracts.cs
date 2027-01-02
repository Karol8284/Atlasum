namespace Atlasum.Core.GoogleDrive;

/// <summary>
/// Provides Google Drive authorization and metadata-only access without exposing OAuth configuration.
/// </summary>
public interface IGoogleDriveProvider
{
    /// <summary>
    /// Gets the current local-process connection state.
    /// </summary>
    GoogleDriveConnectionState GetConnectionState();

    /// <summary>
    /// Starts OAuth authorization and returns the Google consent URL.
    /// </summary>
    GoogleDriveAuthorizationRequest BeginAuthorization();

    /// <summary>
    /// Exchanges an authorization code and stores tokens only for this process.
    /// </summary>
    Task CompleteAuthorizationAsync(
        string state,
        string code,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Clears in-memory OAuth credentials for this Atlasum process.
    /// </summary>
    Task DisconnectAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Lists one metadata-only Drive directory page.
    /// </summary>
    Task<GoogleDriveDirectoryPage> ListDirectoryAsync(
        string parentId,
        string? pageToken = null,
        int pageSize = 100,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Downloads one bounded media preview for explicit local browser display.
    /// </summary>
    Task<GoogleDrivePreviewContent> PreviewAsync(
        string fileId,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Contains the consent URL and matching one-time state for the OAuth callback cookie.
/// </summary>
public sealed record GoogleDriveAuthorizationRequest(Uri AuthorizationUri, string State);

/// <summary>
/// Describes whether Drive OAuth is configured and connected in the current process.
/// </summary>
public sealed record GoogleDriveConnectionState(
    bool IsConfigured,
    bool IsConnected,
    string Scope,
    string? ConfigurationMessage);

/// <summary>
/// Describes a Drive item without exposing file content.
/// </summary>
public sealed record GoogleDriveItem(
    string Id,
    string Name,
    string MimeType,
    bool IsFolder,
    IReadOnlyList<string> ParentIds,
    long? SizeBytes,
    DateTime? CreatedAtUtc,
    DateTime? ModifiedAtUtc,
    string? WebViewLink);

/// <summary>
/// Contains one page of a Drive folder listing.
/// </summary>
public sealed record GoogleDriveDirectoryPage(
    string ParentId,
    IReadOnlyList<GoogleDriveItem> Items,
    string? NextPageToken);

/// <summary>
/// Contains one bounded Drive file preview in memory.
/// </summary>
public sealed record GoogleDrivePreviewContent(
    byte[] Bytes,
    string MimeType,
    long TotalSizeBytes);

/// <summary>
/// Defines bounded metadata-only traversal for one selected Drive folder.
/// </summary>
public sealed record GoogleDriveScanRequest(
    string FolderId,
    string FolderName,
    int MaxDepth = 8,
    int MaxItems = 10_000);

/// <summary>
/// Reports an unscanned Drive branch without exposing authorization material.
/// </summary>
public sealed record GoogleDriveScanError(string ItemId, string ItemName, string Message);

/// <summary>
/// Represents a completed metadata-only Drive index in the local UI.
/// </summary>
public sealed record GoogleDriveScanResult(
    Guid Id,
    string FolderId,
    string FolderName,
    DateTime StartedAtUtc,
    DateTime CompletedAtUtc,
    int FolderCount,
    IReadOnlyList<GoogleDriveItem> Files,
    long TotalSizeBytes,
    IReadOnlyList<GoogleDriveScanError> Errors);

/// <summary>
/// Reports bounded Drive metadata scan progress.
/// </summary>
public sealed record GoogleDriveScanProgress(
    int ProcessedItemCount,
    int FileCount,
    int FolderCount,
    int CurrentDepth);

/// <summary>
/// Represents a safely worded Drive integration failure.
/// </summary>
public class GoogleDriveException : Exception
{
    /// <summary>
    /// Creates a Drive failure without exposing OAuth tokens.
    /// </summary>
    public GoogleDriveException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}
