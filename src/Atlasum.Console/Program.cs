using Atlasum.ConsoleApp;
using Atlasum.Application.Scanning;
using Atlasum.Core.Catalog;
using Atlasum.Core.Operations;
using Atlasum.Core.ScanProfiles;
using Atlasum.Infrastructure.FileSystem;
using Atlasum.Infrastructure.Persistence;
using Atlasum.Infrastructure.Scanning;

try
{
	var startupArguments = StartupArguments.Parse(args);
	var databasePath = startupArguments.DatabasePath ?? AtlasumStoragePaths.GetDefaultDatabasePath();
	if (ConsoleDatabaseMaintenance.IsMaintenanceCommand(startupArguments.CommandArguments))
	{
		return ConsoleDatabaseMaintenance.Run(
			startupArguments.CommandArguments,
			new SqliteDatabaseMaintenanceService(databasePath),
			System.Console.Out,
			System.Console.Error);
	}
	if (ConsoleVaultPreview.IsVaultCommand(startupArguments.CommandArguments))
	{
		return ConsoleVaultPreview.Run(
			startupArguments.CommandArguments,
			System.Console.Out,
			System.Console.Error,
			ConsoleVaultPreview.ReadPasswordFromConsole);
	}

	var fileSystem = new LocalWorkspaceFileSystem();
	var scanSessionRepository = new SqliteScanSessionRepository(databasePath);
	var storageVolumeRepository = new SqliteStorageVolumeRepository(databasePath);
	var storageVolumeRegistration = new StorageVolumeRegistrationService(
		new LocalStorageVolumeIdentityProvider(),
		storageVolumeRepository);
	var application = new ConsoleApplication(
		new ScanWorkspaceService(
			new LocalFileSystemScanner(),
			scanSessionRepository,
			storageVolumeRegistration: storageVolumeRegistration),
		new ScanSessionRecoveryService(scanSessionRepository),
		scanSessionRepository,
		new PersonalCatalogService(new SqliteCatalogRepository(databasePath)),
		new WorkspaceOperationService(
			new SqliteOperationPlanRepository(databasePath),
			fileSystem),
		new ScanProfileService(new SqliteScanProfileRepository(databasePath)));

	return application.Run(startupArguments.CommandArguments, System.Console.Out, System.Console.Error);
}
catch (ArgumentException exception)
{
	System.Console.Error.WriteLine(exception.Message);
	return 2;
}
