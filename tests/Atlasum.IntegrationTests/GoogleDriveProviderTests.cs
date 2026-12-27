using Atlasum.Infrastructure.GoogleDrive;

namespace Atlasum.IntegrationTests;

public sealed class GoogleDriveProviderTests
{
    [Fact]
    public void Unconfigured_provider_fails_closed_without_creating_authorization_url()
    {
        var provider = new GoogleDriveProvider(new GoogleDriveOptions());

        var state = provider.GetConnectionState();

        Assert.False(state.IsConfigured);
        Assert.False(state.IsConnected);
        Assert.NotNull(state.ConfigurationMessage);
        Assert.Throws<Atlasum.Core.GoogleDrive.GoogleDriveException>(
            () => provider.BeginAuthorization());
    }

    [Fact]
    public void Authorization_url_uses_readonly_scope_state_and_PKCE()
    {
        using var provider = CreateConfiguredProvider();

        var authorization = provider.BeginAuthorization();
        var state = authorization.State;
        var query = ParseQuery(authorization.AuthorizationUri.Query);

        Assert.Contains(
            "https://www.googleapis.com/auth/drive.metadata.readonly",
            Uri.UnescapeDataString(query["scope"]));
        Assert.True(query.ContainsKey("state"));
        Assert.Equal(query["state"], authorization.State);
        Assert.True(query.ContainsKey("code_challenge"));
        Assert.Equal("S256", query["code_challenge_method"]);
        Assert.DoesNotContain("drive.readonly", query["scope"]);
        Assert.Equal("http://localhost:5278/drive/callback", query["redirect_uri"]);
    }

    [Fact]
    public async Task Unknown_or_reused_oauth_state_is_rejected()
    {
        using var provider = CreateConfiguredProvider();

        var authorization = provider.BeginAuthorization();

        await Assert.ThrowsAsync<Atlasum.Core.GoogleDrive.GoogleDriveException>(
            () => provider.CompleteAuthorizationAsync("unknown-state", "code"));
        await Assert.ThrowsAsync<ArgumentException>(
            () => provider.CompleteAuthorizationAsync(authorization.State, ""));
    }

    [Fact]
    public void Encrypted_blob_authorization_uses_drive_file_scope_and_PKCE()
    {
        using var provider = CreateConfiguredProvider();

        var authorization = provider.BeginEncryptedBlobAuthorization();
        var query = ParseQuery(authorization.AuthorizationUri.Query);

        Assert.Contains(
            "https://www.googleapis.com/auth/drive.file",
            Uri.UnescapeDataString(query["scope"]));
        Assert.DoesNotContain("drive", query["scope"].Replace("drive.file", "", StringComparison.Ordinal));
        Assert.True(query.ContainsKey("state"));
        Assert.Equal(query["state"], authorization.State);
        Assert.True(query.ContainsKey("code_challenge"));
        Assert.Equal("S256", query["code_challenge_method"]);
    }

    private static GoogleDriveProvider CreateConfiguredProvider() =>
        new(new GoogleDriveOptions
        {
            ClientId = "synthetic-client-id.apps.googleusercontent.com",
            ClientSecret = "synthetic-not-a-real-secret",
            RedirectUri = "http://localhost:5278/drive/callback"
        });

    private static Dictionary<string, string> ParseQuery(string query)
    {
        return query.TrimStart('?')
            .Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(part => part.Split('=', 2))
            .ToDictionary(
                part => Uri.UnescapeDataString(part[0]),
                part => Uri.UnescapeDataString(part.ElementAtOrDefault(1) ?? string.Empty));
    }
}
