using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using Atlasum.Infrastructure.Vault;
using Atlasum.Vault;

namespace Atlasum.IntegrationTests;

public sealed class ProjectBackupAndAutoSyncTests
{
    private const string StrongPassword = "ProjectBackup-StrongPassword-2026!#";

    [Theory]
    [InlineData("../../etc/passwd")]
    [InlineData("projects/../secret.txt")]
    [InlineData("/absolute/path.md")]
    [InlineData("C:\\Windows\\System32\\cmd.exe")]
    [InlineData("projects//empty.md")]
    [InlineData("projects/./file.md")]
    public void LogicalPathValidator_ShouldRejectUnsafePaths(string rawPath)
    {
        Assert.Throws<ArgumentException>(() => LogicalPathValidator.Normalize(rawPath));
    }

    [Fact]
    public void SnapshotAndRestore_ShouldPreserveStructureExcludeDirsAndSupportRetentionRollback()
    {
        var tempRoot = CreateTempDirectory();
        try
        {
            var vaultPath = Path.Combine(tempRoot, "project.vault");
            var sourceDir = Path.Combine(tempRoot, "SampleProject");
            var restoreLatestDir = Path.Combine(tempRoot, "RestoreLatest");
            var restoreHistoryDir = Path.Combine(tempRoot, "RestoreHistory");

            Directory.CreateDirectory(Path.Combine(sourceDir, "notatki", "rok-2026"));
            Directory.CreateDirectory(Path.Combine(sourceDir, ".venv", "lib"));
            Directory.CreateDirectory(Path.Combine(sourceDir, "bin", "Debug"));

            var notePath = Path.Combine(sourceDir, "notatki", "rok-2026", "plan-nauki.md");
            var binaryPath = Path.Combine(sourceDir, "dane.bin");
            var deletedLaterPath = Path.Combine(sourceDir, "do-usuniecia.txt");
            var excludedVenvPath = Path.Combine(sourceDir, ".venv", "lib", "pkg.py");
            var excludedBinPath = Path.Combine(sourceDir, "bin", "Debug", "app.dll");
            var excludedTempPath = Path.Combine(sourceDir, "notatki", "~$draft.docx");

            File.WriteAllText(notePath, "# Plan\nZażółć gęślą jaźń");
            var binaryData = RandomNumberGenerator.GetBytes(2048);
            File.WriteAllBytes(binaryPath, binaryData);
            File.WriteAllText(deletedLaterPath, "critical note v1");
            File.WriteAllText(excludedVenvPath, "should not be backed up");
            File.WriteAllBytes(excludedBinPath, [1, 2, 3]);
            File.WriteAllText(excludedTempPath, "temp lock");

            using (var created = VaultStore.Create(vaultPath, StrongPassword.AsMemory()))
            {
                Assert.NotEmpty(created.GetRecoveryToken());
            }

            using var session = VaultStore.Open(vaultPath, StrongPassword.AsMemory());
            var mapping = new ProjectBackupMapping(
                Guid.NewGuid(),
                "SampleProject",
                sourceDir,
                "projekty/sample-project",
                ProjectBackupMapping.DefaultExclusions,
                RetentionCount: 5);

            ProjectBackupService.SaveMapping(session, mapping);

            // Snapshot 1: adds 3 files, excludes .venv, bin, ~$*
            var firstReport = ProjectBackupService.SnapshotFolder(session, mapping);
            Assert.Equal(3, firstReport.AddedCount);
            Assert.Equal(0, firstReport.UpdatedCount);
            Assert.Equal(0, firstReport.UnchangedCount);
            Assert.Empty(firstReport.Errors);
            Assert.True(firstReport.ExcludedCount >= 3);

            // Snapshot 2 (unchanged): incremental no-op
            var unchangedReport = ProjectBackupService.SnapshotFolder(session, mapping);
            Assert.Equal(0, unchangedReport.AddedCount);
            Assert.Equal(0, unchangedReport.UpdatedCount);
            Assert.Equal(3, unchangedReport.UnchangedCount);
            Assert.Equal(firstReport.Generation, unchangedReport.Generation);

            // Modify 1 file and delete 1 file locally
            File.WriteAllText(notePath, "# Plan v2\nZmieniona treść");
            File.Delete(deletedLaterPath);

            var secondReport = ProjectBackupService.SnapshotFolder(session, mapping);
            Assert.Equal(0, secondReport.AddedCount);
            Assert.Equal(1, secondReport.UpdatedCount);
            Assert.Equal(1, secondReport.UnchangedCount);
            Assert.Equal(1, secondReport.RemovedCount);

            // Restore latest generation -> 2 files, no excluded files
            var latestRestore = ProjectBackupService.RestoreFolder(
                session,
                mapping.TargetVaultPrefix,
                restoreLatestDir);
            Assert.Equal(2, latestRestore.RestoredCount);
            Assert.Empty(latestRestore.Errors);
            Assert.Equal("# Plan v2\nZmieniona treść", File.ReadAllText(Path.Combine(restoreLatestDir, "notatki", "rok-2026", "plan-nauki.md")));
            Assert.Equal(binaryData, File.ReadAllBytes(Path.Combine(restoreLatestDir, "dane.bin")));
            Assert.False(File.Exists(Path.Combine(restoreLatestDir, "do-usuniecia.txt")));
            Assert.False(Directory.Exists(Path.Combine(restoreLatestDir, ".venv")));
            Assert.False(Directory.Exists(Path.Combine(restoreLatestDir, "bin")));

            // Restore retained generation 1 -> recovers deleted file 1:1
            var historyRestore = ProjectBackupService.RestoreFolder(
                session,
                mapping.TargetVaultPrefix,
                restoreHistoryDir,
                snapshotGeneration: firstReport.Generation);
            Assert.Equal(3, historyRestore.RestoredCount);
            Assert.Empty(historyRestore.Errors);
            Assert.Equal("critical note v1", File.ReadAllText(Path.Combine(restoreHistoryDir, "do-usuniecia.txt")));

            // Single-file verified export + delete (history remains intact)
            var currentFiles = ProjectBackupService.ReadManifest(session).Files;
            var noteRecord = Assert.Single(currentFiles, f => f.LogicalPath.EndsWith("plan-nauki.md", StringComparison.Ordinal));
            var singleExportDir = Path.Combine(tempRoot, "SingleExport");
            var exportedPath = ProjectBackupService.ExportProjectFile(session, noteRecord.Id, singleExportDir);
            Assert.Equal("# Plan v2\nZmieniona treść", File.ReadAllText(exportedPath));

            ProjectBackupService.DeleteProjectFile(session, noteRecord.Id);
            Assert.DoesNotContain(
                ProjectBackupService.ReadManifest(session).Files,
                f => f.Id == noteRecord.Id);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void SnapshotFolder_ShouldRetainLastReadableVersion_WhenFileStaysLocked()
    {
        var tempRoot = CreateTempDirectory();
        try
        {
            var vaultPath = Path.Combine(tempRoot, "project.vault");
            var sourceDir = Path.Combine(tempRoot, "SampleProject");
            Directory.CreateDirectory(sourceDir);

            var importantPath = Path.Combine(sourceDir, "important.txt");
            var changingPath = Path.Combine(sourceDir, "changing.txt");
            File.WriteAllText(importantPath, "v1");
            File.WriteAllText(changingPath, "initial");

            using (var created = VaultStore.Create(vaultPath, StrongPassword.AsMemory()))
            {
                Assert.NotEmpty(created.GetRecoveryToken());
            }

            using var session = VaultStore.Open(vaultPath, StrongPassword.AsMemory());
            var mapping = new ProjectBackupMapping(
                Guid.NewGuid(),
                "LockedFile",
                sourceDir,
                "projects/locked-file",
                ProjectBackupMapping.DefaultExclusions,
                RetentionCount: 3);

            ProjectBackupService.SaveMapping(session, mapping);
            ProjectBackupService.SnapshotFolder(session, mapping);

            using (new FileStream(importantPath, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                for (var index = 0; index < 12; index++)
                {
                    File.WriteAllText(changingPath, $"change-{index}");

                    var report = ProjectBackupService.SnapshotFolder(session, mapping);

                    Assert.Equal(0, report.RemovedCount);
                    Assert.Equal(1, report.RetainedCount);
                    Assert.Contains(report.Errors, error => error.Contains("important.txt", StringComparison.Ordinal));
                }
            }

            var restoreDir = Path.Combine(tempRoot, "Restore");
            ProjectBackupService.RestoreFolder(session, mapping.TargetVaultPrefix, restoreDir);
            Assert.Equal("v1", File.ReadAllText(Path.Combine(restoreDir, "important.txt")));
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [WindowsFact]
    public void SnapshotFolder_ShouldRetainFiles_WhenSubdirectoryCannotBeListed()
    {
        var tempRoot = CreateTempDirectory();
        try
        {
            var vaultPath = Path.Combine(tempRoot, "project.vault");
            var sourceDir = Path.Combine(tempRoot, "SampleProject");
            var protectedDir = Path.Combine(sourceDir, "protected");
            Directory.CreateDirectory(protectedDir);
            File.WriteAllText(Path.Combine(protectedDir, "important.txt"), "v1");
            File.WriteAllText(Path.Combine(sourceDir, "readable.txt"), "v1");

            using (var created = VaultStore.Create(vaultPath, StrongPassword.AsMemory()))
            {
                Assert.NotEmpty(created.GetRecoveryToken());
            }

            using var session = VaultStore.Open(vaultPath, StrongPassword.AsMemory());
            var mapping = new ProjectBackupMapping(
                Guid.NewGuid(),
                "UnreadableDirectory",
                sourceDir,
                "projects/unreadable-directory",
                ProjectBackupMapping.DefaultExclusions,
                RetentionCount: 3);

            ProjectBackupService.SaveMapping(session, mapping);
            ProjectBackupService.SnapshotFolder(session, mapping);

            using var identity = WindowsIdentity.GetCurrent();
            var userSid = identity.User ?? throw new InvalidOperationException("Current Windows user has no SID.");
            var protectedDirectory = new DirectoryInfo(protectedDir);
            var rule = new FileSystemAccessRule(
                userSid,
                FileSystemRights.ListDirectory,
                AccessControlType.Deny);
            var security = protectedDirectory.GetAccessControl();
            security.AddAccessRule(rule);

            try
            {
                protectedDirectory.SetAccessControl(security);
                File.WriteAllText(Path.Combine(sourceDir, "readable.txt"), "v2");

                var report = ProjectBackupService.SnapshotFolder(session, mapping);

                Assert.Equal(1, report.RetainedCount);
                Assert.Equal(2, ProjectBackupService.ReadManifest(session).Files.Count);
                Assert.Contains(report.Errors, error => error.Contains("protected", StringComparison.Ordinal));
            }
            finally
            {
                var cleanupSecurity = protectedDirectory.GetAccessControl();
                cleanupSecurity.RemoveAccessRuleSpecific(rule);
                protectedDirectory.SetAccessControl(cleanupSecurity);
            }
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task CloudPushAndPull_ShouldVerifyRoundTripAndDetectConflicts()
    {
        var tempRoot = CreateTempDirectory();
        try
        {
            var vaultPath = Path.Combine(tempRoot, "source.vault");
            var pulledVaultPath = Path.Combine(tempRoot, "pulled.vault");
            var cloudDir = Path.Combine(tempRoot, "cloud-store");
            var objectId = Guid.NewGuid();

            using (var created = VaultStore.Create(vaultPath, StrongPassword.AsMemory()))
            {
                Assert.NotEmpty(created.GetRecoveryToken());
            }

            using (var session = VaultStore.Open(vaultPath, StrongPassword.AsMemory()))
            {
                session.Write("entry-1", "encrypted-sync-check"u8.ToArray());
            }

            var store = new LocalEncryptedBlobStore(cloudDir);
            var pushResult = await ProjectBackupService.PushVaultToCloudAsync(
                store,
                objectId,
                generation: 2,
                expectedBaseGeneration: 1,
                remoteHeadGeneration: 1,
                vaultPath);
            Assert.Equal(ProjectSyncStatus.Synced, pushResult.Status);

            // Conflict on push when remote head diverged
            var conflictPush = await ProjectBackupService.PushVaultToCloudAsync(
                store,
                objectId,
                generation: 3,
                expectedBaseGeneration: 1,
                remoteHeadGeneration: 2,
                vaultPath);
            Assert.Equal(ProjectSyncStatus.Conflict, conflictPush.Status);

            // Pull verified encrypted snapshot to a clean machine path
            var rawBytes = await File.ReadAllBytesAsync(vaultPath);
            var package = new EncryptedObjectPackage(
                objectId,
                generation: 2,
                rawBytes.LongLength,
                Convert.ToHexStringLower(SHA256.HashData(rawBytes)),
                encryptionEpoch: 1);

            var pullResult = await ProjectBackupService.PullVaultFromCloudAsync(
                store,
                package,
                pulledVaultPath,
                localGeneration: null,
                expectedBaseGeneration: null);
            Assert.Equal(ProjectSyncStatus.Synced, pullResult.Status);
            Assert.Equal(rawBytes, await File.ReadAllBytesAsync(pulledVaultPath));

            // Conflict on pull when local diverged
            var conflictPull = await ProjectBackupService.PullVaultFromCloudAsync(
                store,
                package,
                pulledVaultPath,
                localGeneration: 5,
                expectedBaseGeneration: 1);
            Assert.Equal(ProjectSyncStatus.Conflict, conflictPull.Status);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task AutoBackupEngine_ShouldCoalesceRapidChangesIgnoreTempAndPauseOnLock()
    {
        var tempRoot = CreateTempDirectory();
        try
        {
            var backupCalls = 0;
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var mapping = new ProjectBackupMapping(
                Guid.NewGuid(),
                "AutoTest",
                tempRoot,
                "projekty/auto",
                ProjectBackupMapping.DefaultExclusions,
                AutoBackupEnabled: true,
                DebounceSeconds: 1);

            using var engine = new AutoBackupEngine(
                mapping,
                (_, _) =>
                {
                    Interlocked.Increment(ref backupCalls);
                    tcs.TrySetResult(true);
                    return Task.FromResult(new AutoBackupResult(true, []));
                },
                pollingInterval: TimeSpan.FromMinutes(10));

            engine.Start();
            Assert.Equal(AutoBackupState.Watching, engine.Status.State);

            // Temporary / excluded files must not trigger backup
            engine.NotifyChange("notes/~$temp.docx");
            engine.NotifyChange("build/file.tmp");
            engine.NotifyChange(".venv/site-packages/mod.py");
            Assert.Equal(0, engine.Status.PendingChanges);

            // 5 rapid valid edits must coalesce into a single backup call
            for (var i = 0; i < 5; i++)
            {
                engine.NotifyChange($"notes/doc-{i}.md");
            }

            Assert.Equal(AutoBackupState.Debouncing, engine.Status.State);
            var completed = await Task.WhenAny(tcs.Task, Task.Delay(TimeSpan.FromSeconds(5)));
            Assert.Same(tcs.Task, completed);
            await Task.Delay(250);
            Assert.Equal(1, backupCalls);

            // Lock must immediately pause engine (fail-closed)
            engine.PauseForLock();
            Assert.Equal(AutoBackupState.PausedLocked, engine.Status.State);
            engine.NotifyChange("notes/after-lock.md");
            Assert.Equal(AutoBackupState.PausedLocked, engine.Status.State);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "Atlasum.ProjectBackupTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private sealed class WindowsFactAttribute : FactAttribute
    {
        public WindowsFactAttribute()
        {
            if (!OperatingSystem.IsWindows())
            {
                Skip = "Requires Windows ACL behavior.";
            }
        }
    }
}
