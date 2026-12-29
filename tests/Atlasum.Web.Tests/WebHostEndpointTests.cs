using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace Atlasum.Web.Tests;

public sealed class WebHostEndpointTests : IClassFixture<WebHostEndpointTests.AtlasumWebFactory>
{
    private readonly AtlasumWebFactory _factory;

    public WebHostEndpointTests(AtlasumWebFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task GetHealth_ShouldReturnOkHealthy()
    {
        using var client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        var response = await client.GetAsync("/health");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Healthy", body);
    }

    [Fact]
    public async Task DriveConnect_ShouldRedirectNotConfiguredAndDisableCaching_WhenOAuthIsNotConfigured()
    {
        using var client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        var response = await client.GetAsync("/drive/connect");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/drive?oauth=not-configured", response.Headers.Location?.OriginalString);
        Assert.True(response.Headers.CacheControl?.NoStore);
    }

    [Fact]
    public async Task DriveCallback_ShouldRedirectDeniedAndDisableCaching_WhenErrorIsPresent()
    {
        using var client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        var response = await client.GetAsync("/drive/callback?error=access_denied");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/drive?oauth=denied", response.Headers.Location?.OriginalString);
        Assert.True(response.Headers.CacheControl?.NoStore);
    }

    [Fact]
    public async Task DriveCallback_ShouldRedirectInvalidAndClearStateCookie_WhenStateDoesNotMatch()
    {
        using var client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });
        using var request = new HttpRequestMessage(HttpMethod.Get, "/drive/callback?state=expected&code=sample");
        request.Headers.Add("Cookie", "AtlasumDriveOAuthState=different");

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/drive?oauth=invalid", response.Headers.Location?.OriginalString);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Contains(
            response.Headers.GetValues("Set-Cookie"),
            cookie => cookie.StartsWith("AtlasumDriveOAuthState=;", StringComparison.Ordinal));
    }

    [Fact]
    public async Task VaultMedia_ShouldReturnLockedWithSecurityHeaders_WhenNoSessionCookieIsPresent()
    {
        using var client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        var response = await client.GetAsync($"/vault/media/{Guid.NewGuid()}");

        Assert.Equal(HttpStatusCode.Locked, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
    }

    public sealed class AtlasumWebFactory : WebApplicationFactory<Program>, IDisposable
    {
        private readonly string _tempDirectory = Path.Combine(
            Path.GetTempPath(),
            "Atlasum.Web.Tests",
            Guid.NewGuid().ToString("N"));

        protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
        {
            Directory.CreateDirectory(_tempDirectory);
            var databasePath = Path.Combine(_tempDirectory, "atlasum-web-tests.db");

            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Atlasum:DatabasePath"] = databasePath,
                    ["Atlasum:GoogleDrive:ClientId"] = string.Empty,
                    ["Atlasum:GoogleDrive:ClientSecret"] = string.Empty
                });
            });
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (Directory.Exists(_tempDirectory))
            {
                Directory.Delete(_tempDirectory, recursive: true);
            }
        }
    }
}
