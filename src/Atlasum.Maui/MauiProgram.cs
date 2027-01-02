using Atlasum.Application.Backup;
using Atlasum.Application.Dashboard;
using Atlasum.Application.Scanning;
using Atlasum.Core.Analysis;
using Atlasum.Core.Catalog;
using Atlasum.Core.Inventory;
using Atlasum.Core.Operations;
using Atlasum.Core.Persistence;
using Atlasum.Core.ScanProfiles;
using Atlasum.Core.Storage;
using Atlasum.Infrastructure.FileSystem;
using Atlasum.Infrastructure.Gallery;
using Atlasum.Application.Vault;
using Atlasum.Infrastructure.Vault;
using Atlasum.Infrastructure.Persistence;
using Atlasum.Infrastructure.Restic;
using Atlasum.Infrastructure.Scanning;
using Microsoft.Extensions.Logging;
using Microsoft.Maui.Storage;

namespace Atlasum.Maui;

/// <summary>
/// Configures the native MAUI host and its local application dependencies.
/// </summary>
public static class MauiProgram
{
    /// <summary>
    /// Creates the MAUI application using the same local SQLite-backed dashboard services as the web host.
    /// </summary>
    public static MauiApp CreateMauiApp()
    {
#if ANDROID
        MaterializedFolderCleaner.Clean(Path.Combine(FileSystem.AppDataDirectory, "scan-sources"));
#endif
        var databasePath = AtlasumStoragePaths.GetDefaultDatabasePath();
        var builder = MauiApp.CreateBuilder();

        builder
            .UseMauiApp<App>();
        builder.Services.AddMauiBlazorWebView();
        builder.Services.AddSingleton<IBackupWorkerControl, ResticBackupControlClient>();
        builder.Services.AddSingleton<LocalVaultCatalogService>();
        builder.Services.AddSingleton<IVaultHostCapability>(services =>
            services.GetRequiredService<LocalVaultCatalogService>());

        builder.Services.AddSingleton<SqliteScanSessionRepository>(_ => new SqliteScanSessionRepository(databasePath));
        builder.Services.AddSingleton<IScanSessionRepository>(serviceProvider =>
            serviceProvider.GetRequiredService<SqliteScanSessionRepository>());
        builder.Services.AddSingleton<IScanFileQueryRepository>(serviceProvider =>
            serviceProvider.GetRequiredService<SqliteScanSessionRepository>());
        builder.Services.AddSingleton<SqliteStorageVolumeRepository>(
            _ => new SqliteStorageVolumeRepository(databasePath));
        builder.Services.AddSingleton<IStorageVolumeRepository>(serviceProvider =>
            serviceProvider.GetRequiredService<SqliteStorageVolumeRepository>());
        builder.Services.AddSingleton<IStorageVolumeIdentityProvider, LocalStorageVolumeIdentityProvider>();
        builder.Services.AddSingleton<StorageVolumeRegistrationService>();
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
        builder.Services.AddSingleton<CatalogSearchService>();
        builder.Services.AddSingleton<IScanFolderPicker, MauiScanFolderPicker>();
        builder.Services.AddSingleton<IFileScanner, LocalFileSystemScanner>();
        builder.Services.AddSingleton<IMediaMetadataReader, MetadataExtractorMediaMetadataReader>();
        builder.Services.AddSingleton<ILocalMediaThumbnailService, LocalMediaThumbnailService>();
        builder.Services.AddSingleton<ILocalMediaOpener, LocalMediaOpener>();
        builder.Services.AddSingleton<IScanFolderAccessValidator, LocalFileSystemFolderAccessValidator>();
        builder.Services.AddSingleton<ScanWorkspaceService>();
        builder.Services.AddSingleton<ScanFolderWorkspaceService>();
        builder.Services.AddSingleton<ScanProfileWorkspaceService>();
        builder.Services.AddSingleton<ScanSessionRecoveryService>();
        builder.Services.AddSingleton<ScanDetailsService>();
        builder.Services.AddSingleton<ScanComparisonService>();
        builder.Services.AddSingleton<ScanDuplicateCandidatesService>();
        builder.Services.AddSingleton<ScanDuplicateVerificationService>();
        builder.Services.AddSingleton<ScanFileSignatureService>();
        builder.Services.AddSingleton<ScanFolderHealthService>();
        builder.Services.AddSingleton<ScanRecommendationService>();
        builder.Services.AddSingleton<ScanOrganizationPreviewService>();
        builder.Services.AddSingleton<ScanOrganizationOperationService>();
        builder.Services.AddSingleton<ScanContentTimelineService>();
        builder.Services.AddSingleton<ScanCatalogAnnotationService>();
        builder.Services.AddSingleton<ScanGalleryService>();
        builder.Services.AddSingleton<IGalleryThumbnailProvider, LocalGalleryThumbnailProvider>();
        builder.Services.AddSingleton<IGalleryMetadataProvider, MetadataExtractorGalleryMetadataProvider>();
        builder.Services.AddSingleton<ILocalMediaThumbnailWorker, LocalMediaThumbnailWorker>();
        builder.Services.AddSingleton<LocalHostLocationRegistry>();
        builder.Services.AddSingleton<LocalArchiveDiskCatalog>();
        builder.Services.AddSingleton<LocalLogicalVaultCatalog>();
        builder.Services.AddSingleton<LogicalVaultMountCoordinator>();
        builder.Services.AddSingleton<IArchiveDiskCatalog>(serviceProvider =>
            serviceProvider.GetRequiredService<LocalArchiveDiskCatalog>());
        builder.Services.AddSingleton<IArchiveDiskWriteRouter, LocalArchiveDiskWriteRouter>();
        builder.Services.AddSingleton<WorkspaceDashboardService>();
        builder.Services.AddSingleton<LocalMediaCatalogService>();

#if DEBUG
        builder.Services.AddBlazorWebViewDeveloperTools();
        builder.Logging.AddDebug();
#endif

        return builder.Build();
    }
}