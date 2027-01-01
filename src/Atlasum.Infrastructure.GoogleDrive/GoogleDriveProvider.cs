using System.Collections.Concurrent;
using System.Security.Cryptography;
using Atlasum.Core.GoogleDrive;
using Google.Apis.Auth.OAuth2;
using Google.Apis.Auth.OAuth2.Flows;
using Google.Apis.Auth.OAuth2.Requests;
using Google.Apis.Drive.v3;
using Google.Apis.Services;
using Google.Apis.Util;

namespace Atlasum.Infrastructure.GoogleDrive;

/// <summary>
/// Provides metadata-only Google Drive access with process-local OAuth tokens.
/// </summary>
public sealed class GoogleDriveProvider : IGoogleDriveProvider, IDisposable
{
    private const string Scope = DriveService.ScopeConstants.DriveReadonly;
    private const long MaximumPreviewBytes = 32 * 1024 * 1024;
    private const string EncryptedBlobScope = DriveService.ScopeConstants.DriveFile;
    private const string UserId = "atlasum-local-web";
    private static readonly TimeSpan PendingAuthorizationLifetime = TimeSpan.FromMinutes(10);

    private readonly GoogleDriveOptions _options;
    private readonly PkceGoogleAuthorizationCodeFlow? _flow;
    private readonly PkceGoogleAuthorizationCodeFlow? _encryptedBlobFlow;
    private readonly MemoryDataStore _dataStore = new();
    private readonly MemoryDataStore _encryptedBlobDataStore = new();
    private readonly ConcurrentDictionary<string, PendingAuthorization> _pending = new();
    private readonly ConcurrentDictionary<string, PendingAuthorization> _encryptedBlobPending = new();
    private readonly object _connectionSync = new();
    private UserCredential? _credential;
    private DriveService? _drive;
    private UserCredential? _encryptedBlobCredential;
    private DriveService? _encryptedBlobDrive;
    private bool _disposed;

    /// <summary>
    /// Creates a provider whose token lifetime is the current local Atlasum process.
    /// </summary>
    public GoogleDriveProvider(GoogleDriveOptions options)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        if (_options.IsConfigured)
        {
            _flow = new PkceGoogleAuthorizationCodeFlow(
                new GoogleAuthorizationCodeFlow.Initializer
                {
                    ClientSecrets = new ClientSecrets
                    {
                        ClientId = _options.ClientId,
                        ClientSecret = _options.ClientSecret
                    },
                    Scopes = [Scope],
                    DataStore = _dataStore,
                    Prompt = "consent"
                });
            _encryptedBlobFlow = new PkceGoogleAuthorizationCodeFlow(
                new GoogleAuthorizationCodeFlow.Initializer
                {
                    ClientSecrets = new ClientSecrets
                    {
                        ClientId = _options.ClientId,
                        ClientSecret = _options.ClientSecret
                    },
                    Scopes = [EncryptedBlobScope],
                    DataStore = _encryptedBlobDataStore,
                    Prompt = "consent"
                });
        }
    }

    /// <inheritdoc />
    public GoogleDriveConnectionState GetConnectionState()
    {
        lock (_connectionSync)
        {
            return new GoogleDriveConnectionState(
                _options.IsConfigured,
                IsConnectedUnsafe,
                Scope,
                _options.IsConfigured
                    ? null
                    : "Set Atlasum:GoogleDrive:ClientId and ClientSecret locally. RedirectUri is optional unless the Web port differs from its default.");
        }
    }

    /// <inheritdoc />
    public GoogleDriveAuthorizationRequest BeginAuthorization()
    {
        EnsureConfigured();
        PruneExpiredPendingStates();
        var stateBytes = RandomNumberGenerator.GetBytes(32);
        var state = Convert.ToBase64String(stateBytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
        var request = _flow!.CreateAuthorizationCodeRequest(_options.RedirectUri, out var codeVerifier);
        request.State = state;
        if (request is GoogleAuthorizationCodeRequestUrl googleRequest)
        {
            googleRequest.AccessType = "offline";
            googleRequest.Prompt = "consent";
            googleRequest.IncludeGrantedScopes = "true";
        }

        if (!_pending.TryAdd(state, new PendingAuthorization(codeVerifier, DateTime.UtcNow)))
        {
            throw new GoogleDriveException("Could not create a unique OAuth state.");
        }

        return new GoogleDriveAuthorizationRequest(request.Build(), state);
    }

    /// <summary>
    /// Starts separate drive.file authorization for encrypted object backup.
    /// </summary>
    public GoogleDriveAuthorizationRequest BeginEncryptedBlobAuthorization()
    {
        EnsureConfigured();
        PruneExpiredEncryptedBlobStates();
        var stateBytes = RandomNumberGenerator.GetBytes(32);
        var state = Convert.ToBase64String(stateBytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
        var request = _encryptedBlobFlow!.CreateAuthorizationCodeRequest(
            _options.RedirectUri,
            out var codeVerifier);
        request.State = state;
        if (request is GoogleAuthorizationCodeRequestUrl googleRequest)
        {
            googleRequest.AccessType = "offline";
            googleRequest.Prompt = "consent";
            googleRequest.IncludeGrantedScopes = "true";
        }

        if (!_encryptedBlobPending.TryAdd(state, new PendingAuthorization(codeVerifier, DateTime.UtcNow)))
        {
            throw new GoogleDriveException("Could not create a unique encrypted blob OAuth state.");
        }

        return new GoogleDriveAuthorizationRequest(request.Build(), state);
    }

    /// <summary>
    /// Completes separate drive.file authorization.
    /// </summary>
    public async Task CompleteEncryptedBlobAuthorizationAsync(
        string state,
        string code,
        CancellationToken cancellationToken = default)
    {
        EnsureConfigured();
        ArgumentException.ThrowIfNullOrWhiteSpace(state);
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        if (!_encryptedBlobPending.TryRemove(state, out var pending) ||
            DateTime.UtcNow - pending.CreatedAtUtc > PendingAuthorizationLifetime)
        {
            throw new GoogleDriveException("The encrypted blob OAuth state is missing, expired, or already used.");
        }

        try
        {
            var token = await _encryptedBlobFlow!.ExchangeCodeForTokenAsync(
                "atlasum-encrypted-blob",
                code,
                pending.CodeVerifier,
                _options.RedirectUri,
                cancellationToken).ConfigureAwait(false);
            var credential = new UserCredential(
                _encryptedBlobFlow,
                "atlasum-encrypted-blob",
                token);
            var drive = new DriveService(new BaseClientService.Initializer
            {
                HttpClientInitializer = credential,
                ApplicationName = "Atlasum Encrypted Vault"
            });

            lock (_connectionSync)
            {
                _encryptedBlobDrive?.Dispose();
                _encryptedBlobDrive = drive;
                _encryptedBlobCredential = credential;
            }
        }
        catch (Exception exception) when (
            exception is Google.GoogleApiException
            or HttpRequestException
            or Google.Apis.Auth.OAuth2.Responses.TokenResponseException)
        {
            throw new GoogleDriveException(
                "Google encrypted blob authorization could not be completed.",
                exception);
        }
    }

    /// <summary>
    /// Gets whether separate encrypted blob authorization is connected.
    /// </summary>
    public bool IsEncryptedBlobConnected
    {
        get
        {
            lock (_connectionSync)
            {
                return _encryptedBlobCredential is not null &&
                    _encryptedBlobDrive is not null;
            }
        }
    }

    internal DriveService GetEncryptedBlobDrive()
    {
        lock (_connectionSync)
        {
            return _encryptedBlobDrive
                ?? throw new GoogleDriveException(
                    "Connect a Google account with the encrypted blob scope before backup.");
        }
    }

    /// <inheritdoc />
    public async Task CompleteAuthorizationAsync(
        string state,
        string code,
        CancellationToken cancellationToken = default)
    {
        EnsureConfigured();
        ArgumentException.ThrowIfNullOrWhiteSpace(state);
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        if (!_pending.TryRemove(state, out var pending) ||
            DateTime.UtcNow - pending.CreatedAtUtc > PendingAuthorizationLifetime)
        {
            throw new GoogleDriveException("The OAuth state is missing, expired, or already used.");
        }

        try
        {
            var token = await _flow!.ExchangeCodeForTokenAsync(
                UserId,
                code,
                pending.CodeVerifier,
                _options.RedirectUri,
                cancellationToken).ConfigureAwait(false);
            var credential = new UserCredential(_flow, UserId, token);
            var drive = new DriveService(new BaseClientService.Initializer
            {
                HttpClientInitializer = credential,
                ApplicationName = "Atlasum Local Workspace"
            });

            lock (_connectionSync)
            {
                _drive?.Dispose();
                _drive = drive;
                _credential = credential;
            }
        }
        catch (Exception exception) when (
            exception is Google.GoogleApiException
            or HttpRequestException
            or Google.Apis.Auth.OAuth2.Responses.TokenResponseException)
        {
            throw new GoogleDriveException(
                "Google authorization could not be completed. No token was retained.",
                exception);
        }
    }

    /// <inheritdoc />
    public async Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        if (_flow is not null)
        {
            await _flow.DeleteTokenAsync(UserId, cancellationToken).ConfigureAwait(false);
        }

        if (_encryptedBlobFlow is not null)
        {
            await _encryptedBlobFlow.DeleteTokenAsync(
                "atlasum-encrypted-blob",
                cancellationToken).ConfigureAwait(false);
        }

        lock (_connectionSync)
        {
            _drive?.Dispose();
            _drive = null;
            _credential = null;
            _encryptedBlobDrive?.Dispose();
            _encryptedBlobDrive = null;
            _encryptedBlobCredential = null;
        }
        _encryptedBlobPending.Clear();
    }

    /// <inheritdoc />
    public async Task<GoogleDriveDirectoryPage> ListDirectoryAsync(
        string parentId,
        string? pageToken = null,
        int pageSize = 100,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(parentId);
        if (pageSize is < 1 or > 1000)
        {
            throw new ArgumentOutOfRangeException(nameof(pageSize));
        }

        DriveService drive;
        lock (_connectionSync)
        {
            drive = _drive
                ?? throw new GoogleDriveException("Connect a Google account before listing Drive metadata.");
        }

        try
        {
            var escapedParentId = parentId.Replace("\\", "\\\\", StringComparison.Ordinal)
                .Replace("'", "\\'", StringComparison.Ordinal);
            var request = drive.Files.List();
            request.Q = $"'{escapedParentId}' in parents and trashed = false";
            request.Fields = "nextPageToken,files(id,name,mimeType,size,parents,createdTime,modifiedTime,webViewLink)";
            request.PageSize = pageSize;
            request.PageToken = pageToken;
            request.SupportsAllDrives = true;
            request.IncludeItemsFromAllDrives = true;
            request.OrderBy = "folder,name";
            var response = await request.ExecuteAsync(cancellationToken).ConfigureAwait(false);
            return new GoogleDriveDirectoryPage(
                parentId,
                (response.Files ?? [])
                    .Select(MapFile)
                    .ToArray(),
                response.NextPageToken);
        }
        catch (Google.GoogleApiException exception)
        {
            if (exception.HttpStatusCode is System.Net.HttpStatusCode.Unauthorized)
            {
                lock (_connectionSync)
                {
                    _drive?.Dispose();
                    _drive = null;
                    _credential = null;
                }
            }

            throw new GoogleDriveException(
                "Google Drive metadata could not be listed. Verify consent and retry the connection.",
                exception);
        }
        catch (HttpRequestException exception)
        {
            throw new GoogleDriveException(
                "Google Drive is currently unavailable. Retry after checking the network.",
                exception);
        }
    }

    /// <inheritdoc />
    public async Task<GoogleDrivePreviewContent> PreviewAsync(
        string fileId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileId);
        DriveService drive;
        lock (_connectionSync)
        {
            drive = _drive
                ?? throw new GoogleDriveException(
                    "Connect a Google account before requesting a preview.");
        }

        try
        {
            var metadataRequest = drive.Files.Get(fileId);
            metadataRequest.Fields = "id,name,mimeType,size";
            metadataRequest.SupportsAllDrives = true;
            var metadata = await metadataRequest.ExecuteAsync(
                cancellationToken).ConfigureAwait(false);

            if (!IsSupportedPreviewMimeType(metadata.MimeType))
            {
                throw new GoogleDriveException(
                    "Only JPEG, PNG, WebP, MP4 and WebM previews are supported.");
            }

            var size = metadata.Size ?? 0;
            if (size > MaximumPreviewBytes)
            {
                throw new GoogleDriveException(
                    "The Drive preview is larger than the 32 MiB limit.");
            }

            using var output = new MemoryStream(
                checked((int)Math.Max(size, 1)));
            var downloadRequest = drive.Files.Get(fileId);
            downloadRequest.SupportsAllDrives = true;
            await downloadRequest.DownloadAsync(
                output,
                cancellationToken).ConfigureAwait(false);
            if (output.Length > MaximumPreviewBytes)
            {
                throw new GoogleDriveException(
                    "The downloaded preview exceeds the 32 MiB limit.");
            }

            return new GoogleDrivePreviewContent(
                output.ToArray(),
                NormalizePreviewMimeType(metadata.MimeType),
                output.Length);
        }
        catch (Google.GoogleApiException exception)
        {
            throw new GoogleDriveException(
                "The Google Drive preview could not be downloaded. Verify access and retry.",
                exception);
        }
        catch (HttpRequestException exception)
        {
            throw new GoogleDriveException(
                "Google Drive is unavailable while loading the preview.",
                exception);
        }
    }

    /// <summary>
    /// Disposes the current process-local Drive service and clears pending OAuth state.
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        lock (_connectionSync)
        {
            _drive?.Dispose();
            _drive = null;
            _credential = null;
            _encryptedBlobDrive?.Dispose();
            _encryptedBlobDrive = null;
            _encryptedBlobCredential = null;
        }

        _pending.Clear();
        _encryptedBlobPending.Clear();
        _dataStore.Clear();
        _encryptedBlobDataStore.Clear();
    }

    private bool IsConnectedUnsafe => _credential is not null && _drive is not null;

    private static bool IsSupportedPreviewMimeType(string? mimeType)
    {
        return mimeType?.ToLowerInvariant() switch
        {
            "image/jpeg" or "image/png" or "image/webp"
                or "video/mp4" or "video/webm" => true,
            _ => false
        };
    }

    private static string NormalizePreviewMimeType(string? mimeType)
    {
        return mimeType?.ToLowerInvariant() switch
        {
            "image/jpeg" or "image/png" or "image/webp"
                or "video/mp4" or "video/webm" => mimeType.ToLowerInvariant(),
            _ => "application/octet-stream"
        };
    }

    private void EnsureConfigured()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_options.IsConfigured || _flow is null)
        {
            throw new GoogleDriveException(
                "Google Drive OAuth is not configured. Set Atlasum:GoogleDrive:ClientId, ClientSecret and RedirectUri locally.");
        }
    }

    private void PruneExpiredPendingStates()
    {
        var cutoff = DateTime.UtcNow - PendingAuthorizationLifetime;
        foreach (var entry in _pending)
        {
            if (entry.Value.CreatedAtUtc < cutoff)
            {
                _pending.TryRemove(entry.Key, out _);
            }
        }
    }

    private void PruneExpiredEncryptedBlobStates()
    {
        var cutoff = DateTime.UtcNow - PendingAuthorizationLifetime;
        foreach (var entry in _encryptedBlobPending)
        {
            if (entry.Value.CreatedAtUtc < cutoff)
            {
                _encryptedBlobPending.TryRemove(entry.Key, out _);
            }
        }
    }

    private static GoogleDriveItem MapFile(Google.Apis.Drive.v3.Data.File file) =>
        new(
            file.Id ?? string.Empty,
            file.Name ?? "(unnamed)",
            file.MimeType ?? string.Empty,
            string.Equals(
                file.MimeType,
                "application/vnd.google-apps.folder",
                StringComparison.Ordinal),
            file.Parents?.ToArray() ?? [],
            file.Size,
            file.CreatedTimeDateTimeOffset?.UtcDateTime,
            file.ModifiedTimeDateTimeOffset?.UtcDateTime,
            GetHttpsLink(file.WebViewLink));

    private static string? GetHttpsLink(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
        uri.Scheme == Uri.UriSchemeHttps
            ? uri.AbsoluteUri
            : null;

    private sealed record PendingAuthorization(string CodeVerifier, DateTime CreatedAtUtc);
}
