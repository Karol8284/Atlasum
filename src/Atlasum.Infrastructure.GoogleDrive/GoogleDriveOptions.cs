namespace Atlasum.Infrastructure.GoogleDrive;

/// <summary>
/// Configures the local Google Drive OAuth Web client.
/// </summary>
public sealed class GoogleDriveOptions
{
    /// <summary>
    /// Gets the Google OAuth Web client ID.
    /// </summary>
    public string? ClientId { get; init; }

    /// <summary>
    /// Gets the Google OAuth Web client secret.
    /// </summary>
    public string? ClientSecret { get; init; }

    /// <summary>
    /// Gets the exact redirect URI registered in Google Cloud Console.
    /// </summary>
    public string RedirectUri { get; init; } = "http://localhost:5278/drive/callback";

    internal bool IsConfigured =>
        !string.IsNullOrWhiteSpace(ClientId) &&
        !string.IsNullOrWhiteSpace(ClientSecret) &&
        Uri.TryCreate(RedirectUri, UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
}
