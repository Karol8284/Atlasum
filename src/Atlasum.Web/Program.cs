using Atlasum.Application.Dashboard;
using Atlasum.Application.Scanning;
using Atlasum.Core.Analysis;
using Atlasum.Core.Catalog;
using Atlasum.Core.Inventory;
using Atlasum.Core.Operations;
using Atlasum.Core.Persistence;
using Atlasum.Core.ScanProfiles;
using Atlasum.Infrastructure.FileSystem;
using Atlasum.Infrastructure.Persistence;
using Atlasum.Web;
using Atlasum.Web.Components;

var builder = WebApplication.CreateBuilder(args);

var webPort = builder.Configuration.GetValue<int?>("Atlasum:Web:Port") ?? 5278;
if (webPort is < 1024 or > 65535)
{
    throw new InvalidOperationException("Atlasum:Web:Port must be between 1024 and 65535.");
}

builder.WebHost.ConfigureKestrel(options => options.ListenLocalhost(webPort));

var configuredDatabasePath = builder.Configuration["Atlasum:DatabasePath"];
var databasePath = string.IsNullOrWhiteSpace(configuredDatabasePath)
    ? AtlasumStoragePaths.GetDefaultDatabasePath()
    : configuredDatabasePath;

builder.Services
    .AddRazorComponents()
    .AddInteractiveServerComponents();
builder.Services.AddHealthChecks();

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
app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode()
    .AddAdditionalAssemblies(typeof(Atlasum.Presentation.Components.Pages.Dashboard).Assembly);

app.Run();

public partial class Program
{
}