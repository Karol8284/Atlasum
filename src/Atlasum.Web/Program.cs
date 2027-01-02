using Atlasum.Application.Backup;
using Atlasum.Application.GoogleDrive;
using Atlasum.Core.GoogleDrive;
using Atlasum.Core.Inventory;
using Atlasum.Infrastructure.Persistence;
using Atlasum.Infrastructure.Restic;
using Atlasum.Infrastructure.Vault;
using Atlasum.Application.Dashboard;
using Atlasum.Core.Persistence;
using Atlasum.Vault;
using Atlasum.Web.Components;
using Atlasum.Web.DependencyInjection;
using System.Security.Cryptography;
using System.Text;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSingleton<IBackupWorkerControl, ResticBackupControlClient>();
builder.Services.Insert(
    0,
    ServiceDescriptor.Singleton<IStartupFilter, SecurityHeadersStartupFilter>());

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

var googleDriveOptions = builder.Services.AddAtlasumGoogleDrive(builder.Configuration, webPort);
builder.Services
    .AddAtlasumVaultHost(builder.Configuration)
    .AddAtlasumPersistence(databasePath)
    .AddAtlasumScanning();

var app = builder.Build();

app.UseExceptionHandler("/error");
app.UseStaticFiles();
app.UseAntiforgery();

app.MapHealthChecks("/health");
app.MapGet("/vault/media/{mediaObjectId:guid}", async (
    Guid mediaObjectId,
    bool? download,
    HttpContext context,
    LocalVaultCatalogService catalog,
    CancellationToken cancellationToken) =>
{
    const string browserSessionCookie = "AtlasumVaultBrowserSession";
    context.Response.Headers.CacheControl = "no-store";
    context.Response.Headers.Pragma = "no-cache";
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["Referrer-Policy"] = "no-referrer";

    var sessionId = context.Request.Cookies[browserSessionCookie];
    if (string.IsNullOrWhiteSpace(sessionId))
    {
        return Results.StatusCode(StatusCodes.Status423Locked);
    }

    (MediaObject Media, MediaRangeResult Range, Stream? Stream)? preview;
    try
    {
        preview = catalog.OpenMediaPreview(
            sessionId, mediaObjectId, context.Request.Headers.Range.ToString());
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
    catch (VaultException)
    {
        return Results.StatusCode(StatusCodes.Status409Conflict);
    }

    if (preview is null)
    {
        return Results.NotFound();
    }

    var (media, range, stream) = preview.Value;
    if (media.Availability != MediaAvailability.AvailableLocal)
    {
        return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
    }

    if (!range.IsValid)
    {
        context.Response.Headers.AcceptRanges = "bytes";
        context.Response.Headers.ContentRange = $"bytes */{media.Length}";
        return Results.StatusCode(StatusCodes.Status416RangeNotSatisfiable);
    }

    var start = range.Range?.Start ?? 0;
    var length = range.Range?.Length ?? media.Length;
    await using (stream)
    {
        context.Response.Headers.AcceptRanges = "bytes";
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers["X-Content-Type-Options"] = "nosniff";
        context.Response.Headers["Referrer-Policy"] = "no-referrer";
        var extension = media.MimeType switch
        {
            "image/jpeg" => ".jpg",
            "image/png" => ".png",
            "image/webp" => ".webp",
            "application/pdf" => ".pdf",
            "video/mp4" => ".mp4",
            "video/webm" => ".webm",
            _ => ".bin"
        };
        context.Response.Headers.ContentDisposition = download == true
            ? $"attachment; filename=\"vault-media-{media.Id:N}{extension}\""
            : "inline";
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

        await stream!.CopyToAsync(context.Response.Body, cancellationToken);
        return Results.Empty;
    }
});
app.MapGet("/vault/project-files/{fileId:guid}", async (
    Guid fileId,
    bool? download,
    HttpContext context,
    LocalVaultCatalogService catalog,
    CancellationToken cancellationToken) =>
{
    const string browserSessionCookie = "AtlasumVaultBrowserSession";
    context.Response.Headers.CacheControl = "no-store";
    context.Response.Headers.Pragma = "no-cache";
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["Referrer-Policy"] = "no-referrer";

    var sessionId = context.Request.Cookies[browserSessionCookie];
    if (string.IsNullOrWhiteSpace(sessionId))
    {
        return Results.StatusCode(StatusCodes.Status423Locked);
    }

    ProjectFileRecord record;
    Stream stream;
    try
    {
        (record, stream) = catalog.OpenProjectFileRead(sessionId, fileId);
    }
    catch (InvalidOperationException)
    {
        return Results.StatusCode(StatusCodes.Status423Locked);
    }
    catch (KeyNotFoundException)
    {
        return Results.NotFound();
    }
    catch (VaultException)
    {
        return Results.StatusCode(StatusCodes.Status409Conflict);
    }

    await using (stream)
    {
        var ext = Path.GetExtension(record.LogicalPath).ToLowerInvariant();
        var (mimeType, allowInline) = ext switch
        {
            ".jpg" or ".jpeg" => ("image/jpeg", true),
            ".png" => ("image/png", true),
            ".webp" => ("image/webp", true),
            ".pdf" => ("application/pdf", true),
            ".txt" or ".md" or ".json" or ".csv" or ".log" or ".yml" or ".yaml" => ("text/plain; charset=utf-8", true),
            _ => ("application/octet-stream", false)
        };

        var safeFileName = Path.GetFileName(record.LogicalPath).Replace("\"", string.Empty);
        var forceDownload = download == true || !allowInline;
        context.Response.Headers.ContentDisposition = forceDownload
            ? $"attachment; filename=\"{safeFileName}\""
            : "inline";
        context.Response.ContentType = mimeType;
        context.Response.ContentLength = record.Length;
        context.Response.StatusCode = StatusCodes.Status200OK;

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
app.MapGet("/media/thumb/{scanId:guid}/{*relativePath}", async (
    Guid scanId,
    string relativePath,
    IScanSessionRepository scanSessionRepository,
    ILocalMediaThumbnailWorker thumbnailWorker,
    HttpContext context) =>
{
    context.Response.Headers.CacheControl = "private, max-age=3600";
    var session = scanSessionRepository.Get(scanId);
    if (session is null)
    {
        return Results.NotFound();
    }

    var normalizedRelativePath = relativePath.Replace('/', Path.DirectorySeparatorChar);
    var file = session.Files.FirstOrDefault(entry =>
        string.Equals(entry.RelativePath.Replace('/', Path.DirectorySeparatorChar),
            normalizedRelativePath,
            StringComparison.OrdinalIgnoreCase));
    if (file is null)
    {
        return Results.NotFound();
    }

    var rootPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(session.RootPath));
    var fullPath = Path.GetFullPath(Path.Combine(rootPath, normalizedRelativePath));
    var relativeToRoot = Path.GetRelativePath(rootPath, fullPath);
    if (relativeToRoot.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
        || relativeToRoot.Equals("..", StringComparison.Ordinal)
        || Path.IsPathRooted(relativeToRoot))
    {
        return Results.BadRequest();
    }

    if (!System.IO.File.Exists(fullPath))
    {
        return Results.NotFound();
    }

    var result = await thumbnailWorker.GenerateOneAsync(
        new LocalMediaThumbnailRequest(fullPath, 320),
        context.RequestAborted);
    if (result.State is not (LocalMediaThumbnailState.Generated or LocalMediaThumbnailState.Cached)
        || string.IsNullOrWhiteSpace(result.CacheFilePath)
        || !System.IO.File.Exists(result.CacheFilePath))
    {
        return Results.NotFound();
    }

    var cacheHeaders = new Dictionary<string, object?>();
    return Results.Bytes(
        await System.IO.File.ReadAllBytesAsync(result.CacheFilePath, context.RequestAborted),
        "image/jpeg");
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

internal sealed class SecurityHeadersStartupFilter : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) =>
        app =>
        {
            app.Use(async (context, nextMiddleware) =>
            {
                context.Response.OnStarting(() =>
                {
                    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
                    context.Response.Headers["Referrer-Policy"] = "no-referrer";
                    context.Response.Headers["X-Frame-Options"] = "SAMEORIGIN";
                    return Task.CompletedTask;
                });
                await nextMiddleware();
            });
            next(app);
        };
}