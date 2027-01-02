using System.Net;
using System.Net.Http.Headers;
using Atlasum.Application.Backup;
using Atlasum.Application.Vault;
using Atlasum.Infrastructure.Vault;
using Atlasum.Core.Inventory;
using Atlasum.Core.Persistence;
using Atlasum.Web.DependencyInjection;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Atlasum.Web.Tests;

public sealed class WebHostEndpointTests : IClassFixture<WebHostEndpointTests.AtlasumWebFactory>
{
    private static readonly DateTimeOffset HistoryVerificationTimeUtc =
        new(2026, 6, 1, 12, 34, 56, TimeSpan.Zero);
    private static readonly DateTimeOffset HistoryStatusTimeUtc =
        new(2026, 6, 2, 13, 45, 0, TimeSpan.Zero);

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
        Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal("no-referrer", Assert.Single(response.Headers.GetValues("Referrer-Policy")));
        Assert.Equal("SAMEORIGIN", Assert.Single(response.Headers.GetValues("X-Frame-Options")));
    }

    [Fact]
    public async Task DailyUseRoutes_ShouldBeAvailableAndLinked()
    {
        using var client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        foreach (var route in new[] { "/", "/search", "/gallery", "/locations", "/cryptomator" })
        {
            using var response = await client.GetAsync(route);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        var dashboardResponse = await client.GetAsync("/");
        var dashboardHtml = await dashboardResponse.Content.ReadAsStringAsync();
        Assert.Contains("href=\"/search\"", dashboardHtml, StringComparison.Ordinal);
        Assert.Contains("href=\"/gallery\"", dashboardHtml, StringComparison.Ordinal);
        Assert.Contains("href=\"/locations\"", dashboardHtml, StringComparison.Ordinal);
        Assert.Contains("href=\"/cryptomator\"", dashboardHtml, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LocationsPage_ShouldRenderHostRegistryWithoutPermanentDeleteAction()
    {
        using var client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        var response = await client.GetAsync("/locations");
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Lokalizacje", html, StringComparison.Ordinal);
        Assert.Contains("Dyski archiwum", html, StringComparison.Ordinal);
        Assert.Contains("Wybór dysku do zapisu", html, StringComparison.Ordinal);
        Assert.Contains("Automatycznie: najwięcej wolnego miejsca", html, StringComparison.Ordinal);
        Assert.Contains("Ukrycie wpisu nie usuwa", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Usuń trwale", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Delete", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CryptomatorPage_ShouldExposeLogicalVaultMountControls()
    {
        var logicalCatalog = _factory.Services.GetRequiredService<LocalLogicalVaultCatalog>();
        var mountRoot = Path.Combine(
            Path.GetTempPath(),
            "Atlasum.Web.Tests",
            Guid.NewGuid().ToString("N"),
            "mount");
        Directory.CreateDirectory(mountRoot);
        var logicalVaultName = $"TestLogic-{Guid.NewGuid():N}"[..24];
        var logicalVault = logicalCatalog.Register(
            logicalVaultName,
            mountRoot,
            [
                new LogicalVaultDiskMapping(
                    Guid.NewGuid(),
                    "HDD-Test",
                    "Vault",
                    "HDD-Test")
            ]);

        using var client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        var response = await client.GetAsync("/cryptomator");
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Logiczny vault wielodyskowy", html, StringComparison.Ordinal);
        Assert.Contains("Wspólny mount root", html, StringComparison.Ordinal);
        Assert.Contains("Odblokuj podłączone dyski", html, StringComparison.Ordinal);
        Assert.Contains("Zamknij wszystkie podfoldery", html, StringComparison.Ordinal);
        logicalCatalog.Hide(logicalVault.Id);
    }

    [Fact]
    public async Task SearchPage_ShouldExposeOfflineAvailabilityFilter()
    {
        using var client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        var response = await client.GetAsync("/search");
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Dostępność", html, StringComparison.Ordinal);
        Assert.Contains("ONLINE", html, StringComparison.Ordinal);
        Assert.Contains("OFFLINE", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Gallery_ShouldExposeExplicitThumbnailWorkerControls()
    {
        var rootPath = Path.Combine(
            Path.GetTempPath(),
            "Atlasum.Web.Tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(rootPath);
        await File.WriteAllBytesAsync(Path.Combine(rootPath, "photo.jpg"), [1, 2, 3]);
        var repository = _factory.Services.GetRequiredService<IScanSessionRepository>();
        var scan = ScanSession.Create(
            rootPath,
            DateTime.UtcNow.AddMinutes(-1),
            DateTime.UtcNow,
            [
                new FileRecord(
                    "photo.jpg",
                    "photo.jpg",
                    ".jpg",
                    3,
                    DateTime.UtcNow,
                    DateTime.UtcNow,
                    DateTime.UtcNow,
                    FileAttributes.Normal)
            ],
            []);
        repository.Save(scan);

        using var client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        var response = await client.GetAsync("/gallery");
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Galeria", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<progress", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Anuluj miniatury", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MediaThumbnail_ShouldReturnNotFound_WhenScanDoesNotExist()
    {
        using var client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        var response = await client.GetAsync(
            $"/media/thumb/{Guid.NewGuid():D}/missing.jpg");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task LegacyGalleryThumbnailRoute_ShouldNotBeAvailable()
    {
        using var client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        var response = await client.GetAsync(
            $"/gallery/{Guid.NewGuid():D}/missing.jpg");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Request_ShouldBeRejected_WhenHostHeaderIsForeign()
    {
        using var client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        using var foreignRequest = new HttpRequestMessage(HttpMethod.Get, "/health");
        foreignRequest.Headers.Host = "evil.example";
        var foreignResponse = await client.SendAsync(foreignRequest);

        Assert.Equal(HttpStatusCode.BadRequest, foreignResponse.StatusCode);
        Assert.Equal("nosniff", Assert.Single(foreignResponse.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal("no-referrer", Assert.Single(foreignResponse.Headers.GetValues("Referrer-Policy")));
        Assert.Equal("SAMEORIGIN", Assert.Single(foreignResponse.Headers.GetValues("X-Frame-Options")));

        using var localRequest = new HttpRequestMessage(HttpMethod.Get, "/health");
        localRequest.Headers.Host = "localhost";
        var localResponse = await client.SendAsync(localRequest);
        Assert.Equal(HttpStatusCode.OK, localResponse.StatusCode);
    }

    [Fact]
    public void AddAtlasumVaultHost_ShouldUseConfiguredDirectory()
    {
        var tempDirectory = Path.Combine(
            Path.GetTempPath(),
            "Atlasum.Web.ConfiguredVault",
            Guid.NewGuid().ToString("N"));
        var vaultDirectory = Path.Combine(tempDirectory, "vaults");
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Atlasum:Vault:Directory"] = vaultDirectory
            })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAtlasumVaultHost(configuration);

        try
        {
            using var provider = services.BuildServiceProvider();
            var catalog = provider.GetRequiredService<LocalVaultCatalogService>();
            using var created = catalog.Create(
                "ConfiguredVault",
                "StrongConfiguredVaultPassword-2026!#".AsMemory());
            Assert.NotEmpty(created.GetRecoveryToken());

            Assert.Single(Directory.EnumerateFiles(vaultDirectory, "*.vault"));
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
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
        Assert.Equal("no-referrer", Assert.Single(response.Headers.GetValues("Referrer-Policy")));
    }

    [Fact]
    public async Task VaultsPage_ShouldNotRenderPreviewUrl_WhenSessionIsLocked()
    {
        using var client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        var response = await client.GetAsync($"/vaults?PreviewMediaId={Guid.NewGuid():D}");
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain("/vault/media/", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task BackupsPage_ShouldRenderWorkerControlsAndTransferProgress()
    {
        using var client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        var response = await client.GetAsync("/backups");
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Kopie w tle", html, StringComparison.Ordinal);
        Assert.Contains("Uruchom teraz", html, StringComparison.Ordinal);
        Assert.Contains("Wstrzymaj", html, StringComparison.Ordinal);
        var decodedHtml = WebUtility.HtmlDecode(html);
        Assert.Contains("WYSYŁANIE ZMIAN", decodedHtml, StringComparison.Ordinal);
        Assert.Contains("changed-file.txt", decodedHtml, StringComparison.Ordinal);
        Assert.Contains("STAN OCHRONY 3-2-1", decodedHtml, StringComparison.Ordinal);
        Assert.Contains("Reguły synchronizacji", decodedHtml, StringComparison.Ordinal);
        Assert.Contains("HomeNetwork", decodedHtml, StringComparison.Ordinal);
        Assert.Contains(
            HistoryVerificationTimeUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"),
            decodedHtml,
            StringComparison.Ordinal);
        Assert.Contains(
            HistoryStatusTimeUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss zzz"),
            decodedHtml,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task VaultMediaPreview_ShouldServeInlineRangeDownloadAndPagePreview_ThenLockImmediately()
    {
        using var client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });
        var catalog = _factory.Services.GetRequiredService<LocalVaultCatalogService>();
        var vaultName = $"PreviewTest-{Guid.NewGuid():N}"[..24];
        var sessionId = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
        const string password = "StrongPreviewPassword-2026!#987";

        using (var created = catalog.Create(vaultName, password.AsMemory()))
        {
            Assert.NotEmpty(created.GetRecoveryToken());
        }

        catalog.Open(sessionId, vaultName, password.AsMemory());

        // Valid minimal 1x1 PNG bytes (signature + IHDR + IDAT + IEND)
        byte[] samplePng =
        [
            0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
            0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52,
            0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01,
            0x08, 0x06, 0x00, 0x00, 0x00, 0x1F, 0x15, 0xC4,
            0x89, 0x00, 0x00, 0x00, 0x0A, 0x49, 0x44, 0x41,
            0x54, 0x78, 0x9C, 0x63, 0x00, 0x01, 0x00, 0x00,
            0x05, 0x00, 0x01, 0x0D, 0x0A, 0x2D, 0xB4, 0x00,
            0x00, 0x00, 0x00, 0x49, 0x45, 0x4E, 0x44, 0xAE,
            0x42, 0x60, 0x82
        ];

        var imported = await catalog.ImportMediaAsync(
            sessionId,
            new MemoryStream(samplePng),
            samplePng.Length,
            CancellationToken.None);

        // 1. Inline preview stream
        using (var previewRequest = new HttpRequestMessage(HttpMethod.Get, $"/vault/media/{imported.Id:D}"))
        {
            previewRequest.Headers.Add("Cookie", $"AtlasumVaultBrowserSession={sessionId}");
            var previewResponse = await client.SendAsync(previewRequest);
            var payload = await previewResponse.Content.ReadAsByteArrayAsync();

            Assert.Equal(HttpStatusCode.OK, previewResponse.StatusCode);
            Assert.Equal("image/png", previewResponse.Content.Headers.ContentType?.MediaType);
            Assert.True(previewResponse.Headers.CacheControl?.NoStore);
            Assert.Equal("nosniff", Assert.Single(previewResponse.Headers.GetValues("X-Content-Type-Options")));
            Assert.Equal("no-referrer", Assert.Single(previewResponse.Headers.GetValues("Referrer-Policy")));
            Assert.Equal("inline", previewResponse.Content.Headers.ContentDisposition?.DispositionType);
            Assert.Equal(samplePng, payload);
        }

        // 2. Range request (206 Partial Content)
        using (var rangeRequest = new HttpRequestMessage(HttpMethod.Get, $"/vault/media/{imported.Id:D}"))
        {
            rangeRequest.Headers.Add("Cookie", $"AtlasumVaultBrowserSession={sessionId}");
            rangeRequest.Headers.Range = new RangeHeaderValue(0, 7);
            var rangeResponse = await client.SendAsync(rangeRequest);
            var slice = await rangeResponse.Content.ReadAsByteArrayAsync();

            Assert.Equal(HttpStatusCode.PartialContent, rangeResponse.StatusCode);
            Assert.Equal(samplePng[..8], slice);
        }

        using (var invalidRangeRequest = new HttpRequestMessage(HttpMethod.Get, $"/vault/media/{imported.Id:D}"))
        {
            invalidRangeRequest.Headers.Add("Cookie", $"AtlasumVaultBrowserSession={sessionId}");
            invalidRangeRequest.Headers.Range = new RangeHeaderValue(samplePng.Length, null);
            var invalidRangeResponse = await client.SendAsync(invalidRangeRequest);

            Assert.Equal(HttpStatusCode.RequestedRangeNotSatisfiable, invalidRangeResponse.StatusCode);
            Assert.Equal($"bytes */{samplePng.Length}",
                invalidRangeResponse.Content.Headers.ContentRange?.ToString());
        }

        // 3. Download attachment mode
        using (var downloadRequest = new HttpRequestMessage(HttpMethod.Get, $"/vault/media/{imported.Id:D}?download=true"))
        {
            downloadRequest.Headers.Add("Cookie", $"AtlasumVaultBrowserSession={sessionId}");
            var downloadResponse = await client.SendAsync(downloadRequest);

            Assert.Equal(HttpStatusCode.OK, downloadResponse.StatusCode);
            Assert.Equal("attachment", downloadResponse.Content.Headers.ContentDisposition?.DispositionType);
            Assert.EndsWith(
                ".png",
                downloadResponse.Content.Headers.ContentDisposition?.FileName?.Trim('"'),
                StringComparison.Ordinal);
        }

        // 4. Vaults page renders preview panel for selected media
        using (var pageRequest = new HttpRequestMessage(HttpMethod.Get, $"/vaults?PreviewMediaId={imported.Id:D}"))
        {
            pageRequest.Headers.Add("Cookie", $"AtlasumVaultBrowserSession={sessionId}");
            var pageResponse = await client.SendAsync(pageRequest);
            var html = await pageResponse.Content.ReadAsStringAsync();

            Assert.Equal(HttpStatusCode.OK, pageResponse.StatusCode);
            Assert.Contains($"/vault/media/{imported.Id:D}", html, StringComparison.Ordinal);
            Assert.Contains("vault-preview-image", html, StringComparison.Ordinal);
        }

        // 5. Locking session immediately blocks media preview (423 Locked)
        catalog.Lock(sessionId);
        using (var lockedRequest = new HttpRequestMessage(HttpMethod.Get, $"/vault/media/{imported.Id:D}"))
        {
            lockedRequest.Headers.Add("Cookie", $"AtlasumVaultBrowserSession={sessionId}");
            var lockedResponse = await client.SendAsync(lockedRequest);

            Assert.Equal(HttpStatusCode.Locked, lockedResponse.StatusCode);
        }
    }

    [Fact]
    public async Task VaultsPage_ShouldRenderProjectMappingsSnapshotHistoryAndIndexedFiles()
    {
        using var client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });
        var catalog = _factory.Services.GetRequiredService<LocalVaultCatalogService>();
        var vaultName = $"ProjectUi-{Guid.NewGuid():N}"[..24];
        var sessionId = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
        const string password = "StrongProjectUiPassword-2026!#9";
        var sourceDir = Path.Combine(Path.GetTempPath(), "Atlasum.Web.ProjectUi", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(sourceDir, "notes"));
        File.WriteAllText(Path.Combine(sourceDir, "notes", "readme.md"), "# Atlasum V8");

        try
        {
            using (var created = catalog.Create(vaultName, password.AsMemory()))
            {
                Assert.NotEmpty(created.GetRecoveryToken());
            }

            catalog.Open(sessionId, vaultName, password.AsMemory());
            var mapping = new Atlasum.Vault.ProjectBackupMapping(
                Guid.NewGuid(),
                "SampleProject",
                sourceDir,
                "projekty/sample",
                Atlasum.Vault.ProjectBackupMapping.DefaultExclusions,
                AutoBackupEnabled: false,
                DebounceSeconds: 20,
                RetentionCount: 5);

            catalog.SaveProjectMapping(sessionId, mapping);
            var report = catalog.RunProjectSnapshot(sessionId, mapping.MappingId);
            Assert.Equal(1, report.AddedCount);

            using var pageRequest = new HttpRequestMessage(HttpMethod.Get, "/vaults?ProjectSearch=readme.md");
            pageRequest.Headers.Add("Cookie", $"AtlasumVaultBrowserSession={sessionId}");
            var pageResponse = await client.SendAsync(pageRequest);
            var html = await pageResponse.Content.ReadAsStringAsync();

            Assert.Equal(HttpStatusCode.OK, pageResponse.StatusCode);
            Assert.Contains("SampleProject", html, StringComparison.Ordinal);
            Assert.Contains("projekty/sample/notes/readme.md", html, StringComparison.Ordinal);
            Assert.Contains("Historia snapshot", html, StringComparison.Ordinal);
            Assert.Contains("Wykonaj backup teraz", html, StringComparison.Ordinal);

            // Stream single project file inline and download
            var fileRecord = Assert.Single(catalog.GetProjectManifest(sessionId).Files);
            using (var fileRequest = new HttpRequestMessage(HttpMethod.Get, $"/vault/project-files/{fileRecord.Id:D}"))
            {
                fileRequest.Headers.Add("Cookie", $"AtlasumVaultBrowserSession={sessionId}");
                var fileResponse = await client.SendAsync(fileRequest);
                var text = await fileResponse.Content.ReadAsStringAsync();

                Assert.Equal(HttpStatusCode.OK, fileResponse.StatusCode);
                Assert.Equal("# Atlasum V8", text);
                Assert.True(fileResponse.Headers.CacheControl?.NoStore);
                Assert.Equal("nosniff", Assert.Single(fileResponse.Headers.GetValues("X-Content-Type-Options")));
            }

            // Locking immediately blocks project file stream (423 Locked)
            catalog.Lock(sessionId);
            using (var lockedFileRequest = new HttpRequestMessage(HttpMethod.Get, $"/vault/project-files/{fileRecord.Id:D}"))
            {
                lockedFileRequest.Headers.Add("Cookie", $"AtlasumVaultBrowserSession={sessionId}");
                var lockedFileResponse = await client.SendAsync(lockedFileRequest);
                Assert.Equal(HttpStatusCode.Locked, lockedFileResponse.StatusCode);
            }
        }
        finally
        {
            catalog.Lock(sessionId);
            if (Directory.Exists(sourceDir))
            {
                Directory.Delete(sourceDir, recursive: true);
            }
        }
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
            var vaultDirectory = Path.Combine(_tempDirectory, "vaults");

            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Atlasum:DatabasePath"] = databasePath,
                    ["Atlasum:GoogleDrive:ClientId"] = string.Empty,
                    ["Atlasum:GoogleDrive:ClientSecret"] = string.Empty
                });
            });

            builder.ConfigureServices(services =>
            {
                services.RemoveAll<LocalVaultCatalogService>();
                services.RemoveAll<IVaultHostCapability>();
                services.AddSingleton(_ => new LocalVaultCatalogService(vaultDirectory));
                services.AddSingleton<IVaultHostCapability>(sp => sp.GetRequiredService<LocalVaultCatalogService>());
                services.RemoveAll<IBackupWorkerControl>();
                services.AddSingleton<IBackupWorkerControl, SyntheticBackupWorkerControl>();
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

        private sealed class SyntheticBackupWorkerControl : IBackupWorkerControl
        {
            private BackupJobStatus _status = new(
                Guid.Parse("11111111-2222-3333-4444-555555555555"),
                BackupJobState.Running,
                BackupTriggerKind.Manual,
                DateTimeOffset.UtcNow,
                LastSnapshotId: "synthetic-snapshot");

            public Task<BackupWorkerSnapshot> GetSnapshotAsync(
                CancellationToken cancellationToken = default) =>
                Task.FromResult(new BackupWorkerSnapshot(
                    [_status],
                    [
                        new BackupProgress(
                            Guid.NewGuid(),
                            "projects",
                            BackupProgressState.Running,
                            BackupProgressDirection.Upload,
                            10,
                            4,
                            1024,
                            512,
                            ["changed-file.txt"])
                    ],
                    [
                        new BackupWorkerJobPolicy(
                            _status.JobId,
                            "Projekty",
                            "projects",
                            new BackupTriggerPolicy(
                                RunOnStartup: true,
                                DailyLocalTimes: [new TimeOnly(2, 0)],
                                AllowedNetworkNames: ["HomeNetwork"]))
                    ],
                    StatusHistory:
                    [
                        new BackupJobStatusHistoryEntry(
                            HistoryStatusTimeUtc,
                            _status with
                            {
                                LastVerificationAtUtc = HistoryVerificationTimeUtc,
                                LastVerificationSucceeded = true
                            })
                    ]));

            public Task TriggerAsync(
                BackupTriggerContext trigger,
                CancellationToken cancellationToken = default) =>
                Task.CompletedTask;

            public Task PauseAsync(
                Guid jobId,
                string reason,
                TimeSpan? duration = null,
                CancellationToken cancellationToken = default)
            {
                _status = _status with
                {
                    State = BackupJobState.Paused,
                    PauseReason = reason
                };
                return Task.CompletedTask;
            }

            public Task ResumeAsync(
                Guid jobId,
                CancellationToken cancellationToken = default)
            {
                _status = _status with
                {
                    State = BackupJobState.Idle,
                    PauseReason = null
                };
                return Task.CompletedTask;
            }

            public Task UpdateTriggerPolicyAsync(
                Guid jobId,
                BackupTriggerPolicy policy,
                CancellationToken cancellationToken = default) =>
                Task.CompletedTask;

            public Task<BackupVerificationResult> VerifyLatestAsync(
                Guid jobId,
                CancellationToken cancellationToken = default) =>
                Task.FromResult(new BackupVerificationResult(
                    true,
                    "synthetic-snapshot",
                    1,
                    32,
                    []));
        }
    }
}
