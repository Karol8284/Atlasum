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
using Atlasum.Core.Storage;
using Atlasum.Infrastructure.FileSystem;
using Atlasum.Infrastructure.GoogleDrive;
using Atlasum.Infrastructure.Gallery;
using Atlasum.Infrastructure.Persistence;
using Atlasum.Infrastructure.Scanning;
using Atlasum.Infrastructure.Vault;

namespace Atlasum.Web.DependencyInjection;

/// <summary>
/// Organizes Atlasum Web host dependency registrations by module boundary.
/// </summary>
public static class AtlasumWebServiceCollectionExtensions
{
    /// <summary>
    /// Registers SQLite repositories, catalog services, and workspace operations.
    /// </summary>
    public static IServiceCollection AddAtlasumPersistence(
        this IServiceCollection services,
        string databasePath)
    {
        services.AddSingleton<SqliteScanSessionRepository>(_ => new SqliteScanSessionRepository(databasePath));
        services.AddSingleton<IScanSessionRepository>(sp => sp.GetRequiredService<SqliteScanSessionRepository>());
        services.AddSingleton<IScanFileQueryRepository>(sp => sp.GetRequiredService<SqliteScanSessionRepository>());
        services.AddSingleton<SqliteStorageVolumeRepository>(
            _ => new SqliteStorageVolumeRepository(databasePath));
        services.AddSingleton<IStorageVolumeRepository>(
            sp => sp.GetRequiredService<SqliteStorageVolumeRepository>());
        services.AddSingleton<IStorageVolumeIdentityProvider, LocalStorageVolumeIdentityProvider>();
        services.AddSingleton<StorageVolumeRegistrationService>();
        services.AddSingleton<SqliteScanProfileRepository>(_ => new SqliteScanProfileRepository(databasePath));
        services.AddSingleton<IScanProfileRepository>(sp => sp.GetRequiredService<SqliteScanProfileRepository>());
        services.AddSingleton<SqliteCatalogRepository>(_ => new SqliteCatalogRepository(databasePath));
        services.AddSingleton<ICatalogRepository>(sp => sp.GetRequiredService<SqliteCatalogRepository>());
        services.AddSingleton<ICatalogViewRepository>(sp => sp.GetRequiredService<SqliteCatalogRepository>());
        services.AddSingleton<PersonalCatalogService>();
        services.AddSingleton<CatalogViewService>();
        services.AddSingleton<SqliteOperationPlanRepository>(_ => new SqliteOperationPlanRepository(databasePath));
        services.AddSingleton<IOperationPlanRepository>(sp => sp.GetRequiredService<SqliteOperationPlanRepository>());
        services.AddSingleton<IWorkspaceFileSystem, LocalWorkspaceFileSystem>();
        services.AddSingleton<WorkspaceOperationService>();
        services.AddSingleton<SnapshotDifferenceAnalyzer>();
        services.AddScoped<CatalogSearchService>();
        return services;
    }

    /// <summary>
    /// Registers scanning, analysis, recommendation, and dashboard services.
    /// </summary>
    public static IServiceCollection AddAtlasumScanning(this IServiceCollection services)
    {
        services.AddSingleton<IScanFolderPicker, UnsupportedScanFolderPicker>();
        services.AddSingleton<IFileScanner, LocalFileSystemScanner>();
        services.AddSingleton<IMediaMetadataReader, MetadataExtractorMediaMetadataReader>();
        services.AddSingleton<ILocalMediaThumbnailService, LocalMediaThumbnailService>();
        services.AddSingleton<ILocalMediaOpener, LocalMediaOpener>();
        services.AddSingleton<IScanFolderAccessValidator, LocalFileSystemFolderAccessValidator>();
        services.AddScoped<ScanWorkspaceService>();
        services.AddScoped<ScanFolderWorkspaceService>();
        services.AddScoped<ScanProfileWorkspaceService>();
        services.AddScoped<ScanSessionRecoveryService>();
        services.AddScoped<ScanDetailsService>();
        services.AddScoped<ScanComparisonService>();
        services.AddScoped<ScanDuplicateCandidatesService>();
        services.AddScoped<ScanDuplicateVerificationService>();
        services.AddScoped<ScanFileSignatureService>();
        services.AddScoped<ScanFolderHealthService>();
        services.AddScoped<ScanRecommendationService>();
        services.AddScoped<ScanOrganizationPreviewService>();
        services.AddScoped<ScanOrganizationOperationService>();
        services.AddScoped<ScanContentTimelineService>();
        services.AddScoped<ScanCatalogAnnotationService>();
        services.AddScoped<ScanGalleryService>();
        services.AddSingleton<IGalleryThumbnailProvider, LocalGalleryThumbnailProvider>();
        services.AddSingleton<IGalleryMetadataProvider, MetadataExtractorGalleryMetadataProvider>();
        services.AddSingleton<ILocalMediaThumbnailWorker, LocalMediaThumbnailWorker>();
        services.AddSingleton<LocalHostLocationRegistry>();
        services.AddSingleton<LocalArchiveDiskCatalog>();
        services.AddSingleton<LocalLogicalVaultCatalog>();
        services.AddSingleton<LogicalVaultMountCoordinator>();
        services.AddSingleton<IArchiveDiskCatalog>(sp =>
            sp.GetRequiredService<LocalArchiveDiskCatalog>());
        services.AddSingleton<IArchiveDiskWriteRouter, LocalArchiveDiskWriteRouter>();
        services.AddScoped<WorkspaceDashboardService>();
        services.AddScoped<LocalMediaCatalogService>();
        return services;
    }

    /// <summary>
    /// Registers the isolated read-only Google Drive metadata adapter and workspace service.
    /// </summary>
    public static GoogleDriveOptions AddAtlasumGoogleDrive(
        this IServiceCollection services,
        IConfiguration configuration,
        int webPort)
    {
        var googleDriveOptions = new GoogleDriveOptions
        {
            ClientId = configuration["Atlasum:GoogleDrive:ClientId"],
            ClientSecret = configuration["Atlasum:GoogleDrive:ClientSecret"],
            RedirectUri = configuration["Atlasum:GoogleDrive:RedirectUri"]
                ?? $"http://localhost:{webPort}/drive/callback"
        };
        services.AddSingleton(googleDriveOptions);
        services.AddSingleton<GoogleDriveProvider>();
        services.AddSingleton<IGoogleDriveProvider>(sp => sp.GetRequiredService<GoogleDriveProvider>());
        services.AddScoped<GoogleDriveWorkspaceService>();
        return googleDriveOptions;
    }

    /// <summary>
    /// Registers the host-owned local Vault catalog service.
    /// </summary>
    public static IServiceCollection AddAtlasumVaultHost(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var vaultDirectory = configuration["Atlasum:Vault:Directory"];
        if (string.IsNullOrWhiteSpace(vaultDirectory))
        {
            services.AddSingleton<LocalVaultCatalogService>();
        }
        else
        {
            services.AddSingleton(_ => new LocalVaultCatalogService(vaultDirectory));
        }

        services.AddSingleton(_ => new CryptomatorCliService(
            configuration["Atlasum:Cryptomator:ExecutablePath"]));
        services.AddSingleton<IVaultHostCapability>(sp => sp.GetRequiredService<LocalVaultCatalogService>());
        return services;
    }
}
