using Atlasum.Application.Dashboard;
using Atlasum.Application.GoogleDrive;
using Atlasum.Application.Scanning;
using Atlasum.Application.Vault;
using Atlasum.Core.Analysis;
using Atlasum.Core.Catalog;
using Atlasum.Core.GoogleDrive;
using Atlasum.Core.Inventory;
using Atlasum.Core.Operations;
using Atlasum.Core.Persistence;
using Atlasum.Core.ScanProfiles;
using Atlasum.Infrastructure.FileSystem;
using Atlasum.Infrastructure.GoogleDrive;
using Atlasum.Infrastructure.Vault;
using Atlasum.Infrastructure.Persistence;
using Atlasum.Vault;
using Atlasum.Web;
using Atlasum.Web.Components;
using System.Security.Cryptography;
using System.Text;

var builder = WebApplication.CreateBuilder(args);

var webPort = builder.Configuration.GetValue<int?>("Atlasum:Web:Port") ?? 5278;
if (webPort is < 1024 or > 65535)
{
    throw new InvalidOperationException("Atlasum:Web:Port must be between 1024 and 65535.");
}

// Keep loopback binding by default outside containers.
// Docker sets Atlasum:Web:BindAnyInterface=true and should publish the port to 127.0.0.1 on the host.
const long maximumMediaRequestBytes = 20L * 1024 * 1024;
var bindAnyInterface = builder.Configuration.GetValue<bool>("Atlasum:Web:BindAnyInterface");
builder.WebHost.ConfigureKestrel(options =>
{
    if (bindAnyInterface)
    {
        options.ListenAnyIP(webPort);
    }
    else
    {
        options.ListenLocalhost(webPort);
    }

    options.Limits.MaxRequestBodySize = maximumMediaRequestBytes;
});

var configuredDatabasePath = builder.Configuration["Atlasum:DatabasePath"];
var databasePath = string.IsNullOrWhiteSpace(configuredDatabasePath)
    ? AtlasumStoragePaths.GetDefaultDatabasePath()
    : configuredDatabasePath;

builder.Services
    .AddRazorPages()
    .AddRazorPagesOptions(options =>
    {
        options.Conventions.AddPageApplicationModelConvention(
            "/Vaults",
            model => model.Filters.Add(
                new Microsoft.AspNetCore.Mvc.RequestFormLimitsAttribute
                {
                    MultipartBodyLengthLimit = maximumMediaRequestBytes
                }));
    });
builder.Services
    .AddRazorComponents()
    .AddInteractiveServerComponents();
builder.Services.AddHealthChecks();

var googleDriveOptions = new GoogleDriveOptions
{
    ClientId = builder.Configuration["Atlasum:GoogleDrive:ClientId"],
    ClientSecret = builder.Configuration["Atlasum:GoogleDrive:ClientSecret"],
    RedirectUri = builder.Configuration["Atlasum:GoogleDrive:RedirectUri"]
        ?? $"http://localhost:{webPort}/drive/callback"
};
builder.Services.AddSingleton(googleDriveOptions);
builder.Services.AddSingleton<GoogleDriveProvider>();
builder.Services.AddSingleton<IGoogleDriveProvider>(services =>
    services.GetRequiredService<GoogleDriveProvider>());
builder.Services.AddScoped<GoogleDriveWorkspaceService>();
builder.Services.AddSingleton<LocalVaultCatalogService>();
builder.Services.AddSingleton<IVaultHostCapability>(services =>
    services.GetRequiredService<LocalVaultCatalogService>());

builder.Services.AddSingleton<SqliteScanSessionRepository>(_ => new SqliteScanSessionRepository(databasePath));
builder.Services.AddSingleton<IScanSessionRepository>(serviceProvider =>
    serviceProvider.GetRequiredService<SqliteScanSessionRepository>());
builder.Services.AddSingleton<SqliteScanProfileRepository>(_ => new SqliteScanProfileRepository(databasePath));
builder.Services.AddSingleton<IScanProfileRepository>(serviceProvider =>
    serviceProvider.GetRequiredService<SqliteScanProfileRepository>());
builder.Services.AddSingleton<SqliteCatalogRepository>(_ => new SqliteCatalogRepository(databasePath));
builder.Services.AddSingleton<ICatalogRepository>(serviceProvider =>
    serviceProvider.GetRequiredService<SqliteCatalogRepository>());
builder.Services.AddSingleton<ICatalogViewRepository>(serviceProvider =>
    serviceProvider.GetRequiredService<SqliteCatalogRepository>());
builder.Services.AddSingleton<PersonalCatalogService>();
builder.Services.AddSingleton<CatalogViewService>();
builder.Services.AddSingleton<SqliteOperationPlanRepository>(_ => new SqliteOperationPlanRepository(databasePath));
builder.Services.AddSingleton<IOperationPlanRepository>(serviceProvider =>
    serviceProvider.GetRequiredService<SqliteOperationPlanRepository>());
builder.Services.AddSingleton<IWorkspaceFileSystem, LocalWorkspaceFileSystem>();
builder.Services.AddSingleton<WorkspaceOperationService>();
builder.Services.AddSingleton<SnapshotDifferenceAnalyzer>();
builder.Services.AddScoped<CatalogSearchService>();
builder.Services.AddSingleton<IScanFolderPicker, UnsupportedScanFolderPicker>();
builder.Services.AddSingleton<IFileScanner, LocalFileSystemScanner>();
builder.Services.AddSingleton<IScanFolderAccessValidator, LocalFileSystemFolderAccessValidator>();
builder.Services.AddScoped<ScanWorkspaceService>();
builder.Services.AddScoped<ScanFolderWorkspaceService>();
builder.Services.AddScoped<ScanProfileWorkspaceService>();
builder.Services.AddScoped<ScanSessionRecoveryService>();
builder.Services.AddScoped<ScanDetailsService>();
builder.Services.AddScoped<ScanComparisonService>();
builder.Services.AddScoped<ScanDuplicateCandidatesService>();
builder.Services.AddScoped<ScanDuplicateVerificationService>();
builder.Services.AddScoped<ScanFileSignatureService>();
builder.Services.AddScoped<ScanFolderHealthService>();
builder.Services.AddScoped<ScanRecommendationService>();
builder.Services.AddScoped<ScanOrganizationPreviewService>();
builder.Services.AddScoped<ScanOrganizationOperationService>();
builder.Services.AddScoped<ScanContentTimelineService>();
builder.Services.AddScoped<ScanCatalogAnnotationService>();
builder.Services.AddScoped<WorkspaceDashboardService>();

var app = builder.Build();

app.UseExceptionHandler("/error");
app.UseStaticFiles();
app.UseAntiforgery();

app.MapHealthChecks("/health");
app.MapGet("/vault/media/{mediaObjectId:guid}", async (
    Guid mediaObjectId,
    HttpContext context,
    LocalVaultCatalogService catalog,
    CancellationToken cancellationToken) =>
{
    const string browserSessionCookie = "AtlasumVaultBrowserSession";
    context.Response.Headers.CacheControl = "no-store";
    context.Response.Headers.Pragma = "no-cache";
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";

    var sessionId = context.Request.Cookies[browserSessionCookie];
    if (string.IsNullOrWhiteSpace(sessionId))
    {
        return Results.StatusCode(StatusCodes.Status423Locked);
    }

    var openSession = catalog.GetOpenSession(sessionId);
    if (openSession is null)
    {
        return Results.StatusCode(StatusCodes.Status423Locked);
    }

    var media = openSession.Media
        .SingleOrDefault(item => item.Id == mediaObjectId);
    if (media is null)
    {
        return Results.NotFound();
    }

    if (media.Availability != MediaAvailability.AvailableLocal)
    {
        return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
    }

    var range = MediaRangeParser.Parse(
        context.Request.Headers.Range.ToString(),
        media.Length);
    if (!range.IsValid)
    {
        context.Response.Headers.AcceptRanges = "bytes";
        context.Response.Headers.ContentRange = $"bytes */{media.Length}";
        return Results.StatusCode(StatusCodes.Status416RangeNotSatisfiable);
    }

    var start = range.Range?.Start ?? 0;
    var length = range.Range?.Length ?? media.Length;
    Stream stream;
    try
    {
        stream = catalog.OpenMediaRead(
            sessionId,
            mediaObjectId,
            start,
            length);
    }
    catch (VaultMediaException exception) when (
        exception.FailureState == MediaFailureState.Locked)
    {
        return Results.StatusCode(StatusCodes.Status423Locked);
    }
    catch (VaultMediaException exception) when (
        exception.FailureState == MediaFailureState.UnsupportedMediaType ||
        exception.FailureState == MediaFailureState.SignatureMismatch)
    {
        return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
    }
    catch (VaultMediaException)
    {
        return Results.StatusCode(StatusCodes.Status409Conflict);
    }
    catch (KeyNotFoundException)
    {
        return Results.NotFound();
    }
    catch (InvalidOperationException)
    {
        return Results.StatusCode(StatusCodes.Status423Locked);
    }

    await using (stream)
    {
        context.Response.Headers.AcceptRanges = "bytes";
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers["X-Content-Type-Options"] = "nosniff";
        context.Response.ContentType = media.MimeType;
        context.Response.ContentLength = length;

        if (range.IsRangeRequest)
        {
            context.Response.StatusCode = StatusCodes.Status206PartialContent;
            context.Response.Headers.ContentRange =
                $"bytes {start}-{start + length - 1}/{media.Length}";
        }
        else
        {
            context.Response.StatusCode = StatusCodes.Status200OK;
        }

        await stream.CopyToAsync(context.Response.Body, cancellationToken);
        return Results.Empty;
    }
});
app.MapGet("/drive/connect", (GoogleDriveWorkspaceService drive, HttpContext context) =>
{
    context.Response.Headers.CacheControl = "no-store";
    try
    {
        var request = drive.BeginAuthorization();
        context.Response.Cookies.Append(
            "AtlasumDriveOAuthState",
            request.State,
            new CookieOptions
            {
                HttpOnly = true,
                IsEssential = true,
                MaxAge = TimeSpan.FromMinutes(10),
                SameSite = SameSiteMode.Lax,
                Secure = Uri.TryCreate(googleDriveOptions.RedirectUri, UriKind.Absolute, out var redirectUri) &&
                         redirectUri.Scheme == Uri.UriSchemeHttps
            });
        return Results.Redirect(request.AuthorizationUri.AbsoluteUri);
    }
    catch (GoogleDriveException)
    {
        return Results.Redirect("/drive?oauth=not-configured");
    }
});
app.MapGet("/drive/callback", async (
    string? state,
    string? code,
    string? error,
    GoogleDriveWorkspaceService drive,
    HttpContext context,
    CancellationToken cancellationToken) =>
{
    context.Response.Headers.CacheControl = "no-store";
    var browserState = context.Request.Cookies["AtlasumDriveOAuthState"];
    context.Response.Cookies.Delete("AtlasumDriveOAuthState");
    if (!string.IsNullOrWhiteSpace(error))
    {
        return Results.Redirect("/drive?oauth=denied");
    }

    if (string.IsNullOrWhiteSpace(state) || string.IsNullOrWhiteSpace(code))
    {
        return Results.Redirect("/drive?oauth=invalid");
    }

    if (string.IsNullOrWhiteSpace(browserState) ||
        !CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(browserState),
            Encoding.UTF8.GetBytes(state)))
    {
        return Results.Redirect("/drive?oauth=invalid");
    }

    try
    {
        await drive.CompleteAuthorizationAsync(state, code, cancellationToken);
        return Results.Redirect("/drive?oauth=success");
    }
    catch (GoogleDriveException)
    {
        return Results.Redirect("/drive?oauth=failed");
    }
});
app.MapStaticAssets();
app.MapRazorPages();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode()
    .AddAdditionalAssemblies(typeof(Atlasum.Presentation.Components.Pages.Dashboard).Assembly);

app.Run();

public partial class Program
{
}