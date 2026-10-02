using Atlasum.ConsoleApp;
using Atlasum.Application.Scanning;
using Atlasum.Core.Catalog;
using Atlasum.Core.Operations;
using Atlasum.Core.ScanProfiles;
using Atlasum.Infrastructure.FileSystem;
using Atlasum.Infrastructure.Persistence;

namespace Atlasum.IntegrationTests;

public sealed class ConsoleApplicationPlanTests
{
    [Fact]
    public void RunPlan_RequiresApprovalAndConfirmationBeforeMovingAFile()
    {
        var rootPath = CreateTemporaryDirectory();
        var databasePath = Path.Combine(CreateTemporaryDirectory(), "atlasum.db");
        var sourcePath = Path.Combine(rootPath, "incoming.txt");
        var destinationPath = Path.Combine(rootPath, "organized.txt");
        File.WriteAllText(sourcePath, "private data");

        try
        {
            var application = CreateApplication(databasePath);
            using var output = new StringWriter();
            using var error = new StringWriter();

            Assert.Equal(0, application.Run(["plan", "move", rootPath, sourcePath, destinationPath], output, error));
            var planId = ReadPlanId(output.ToString());
            output.GetStringBuilder().Clear();

            Assert.Equal(1, application.Run(["plan", "execute", planId.ToString("D"), "--confirm"], output, error));
            Assert.True(File.Exists(sourcePath));
            output.GetStringBuilder().Clear();
            error.GetStringBuilder().Clear();

            Assert.Equal(0, application.Run(["plan", "validate", planId.ToString("D")], output, error));
            output.GetStringBuilder().Clear();
            Assert.Equal(0, application.Run(["plan", "approve", planId.ToString("D")], output, error));
            output.GetStringBuilder().Clear();
            Assert.Equal(0, application.Run(["plan", "execute", planId.ToString("D"), "--confirm"], output, error));

            Assert.False(File.Exists(sourcePath));
            Assert.Equal("private data", File.ReadAllText(destinationPath));
            output.GetStringBuilder().Clear();

            Assert.Equal(0, application.Run(["plan", "undo", planId.ToString("D"), "--confirm"], output, error));

            Assert.True(File.Exists(sourcePath));
            Assert.False(File.Exists(destinationPath));
            Assert.Equal("private data", File.ReadAllText(sourcePath));
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
            Directory.Delete(Path.GetDirectoryName(databasePath)!, recursive: true);
        }
    }

    private static ConsoleApplication CreateApplication(string databasePath)
    {
        var fileSystem = new LocalWorkspaceFileSystem();
        var scanSessionRepository = new SqliteScanSessionRepository(databasePath);
        return new ConsoleApplication(
            new ScanWorkspaceService(new LocalFileSystemScanner(), scanSessionRepository),
            new ScanSessionRecoveryService(scanSessionRepository),
            scanSessionRepository,
            new PersonalCatalogService(new SqliteCatalogRepository(databasePath)),
            new WorkspaceOperationService(new SqliteOperationPlanRepository(databasePath), fileSystem),
            new ScanProfileService(new SqliteScanProfileRepository(databasePath)));
    }

    private static Guid ReadPlanId(string output)
    {
        var value = output
            .Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries)
            .Single(line => line.StartsWith("Plan ID: ", StringComparison.Ordinal))
            .Replace("Plan ID: ", string.Empty, StringComparison.Ordinal);
        return Guid.Parse(value);
    }

    private static string CreateTemporaryDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "Atlasum.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}