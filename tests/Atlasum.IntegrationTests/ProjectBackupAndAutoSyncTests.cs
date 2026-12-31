using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Atlasum.Infrastructure.Vault;
using Atlasum.Vault;

namespace Atlasum.IntegrationTests;

public sealed class ProjectBackupAndAutoSyncTests
{
    private const string StrongPassword = "ProjectBackup-StrongPassword-2026!#";
    private const string Version1ManifestJson = """{"version":1,"mappings":[{"mappingId":"11111111-2222-3333-4444-555555555555","name":"Fixture","sourceFolderPath":"/fixture/source","targetVaultPrefix":"projects/fixture","exclusionPatterns":["bin"],"maxFileSizeBytes":16777216,"autoBackupEnabled":false,"debounceSeconds":20,"retentionCount":10}],"files":[{"id":"febb90c9-ab47-4683-ac94-22dcfa7c038a","opaquePath":"proj-febb90c9ab474683ac9422dcfa7c038a","logicalPath":"projects/fixture/important.txt","length":2,"contentHash":"3bfc269594ef649228e9a74bab00f042efc91d5acc6fbee31a382e80d42388fe","lastWriteTimeUtc":"2026-12-30T20:05:24.6999313+00:00","generation":3}],"history":[{"generation":3,"mappingId":"11111111-2222-3333-4444-555555555555","targetVaultPrefix":"projects/fixture","createdAtUtc":"2026-12-30T20:05:26.9635146+00:00","files":[{"id":"febb90c9-ab47-4683-ac94-22dcfa7c038a","opaquePath":"proj-febb90c9ab474683ac9422dcfa7c038a","logicalPath":"projects/fixture/important.txt","length":2,"contentHash":"3bfc269594ef649228e9a74bab00f042efc91d5acc6fbee31a382e80d42388fe","lastWriteTimeUtc":"2026-12-30T20:05:24.6999313+00:00","generation":3}]}]}""";

    [Fact]
    public void Retention_ShouldKeepPreviousDayVersion_WhenFilesChangeRepeatedly()
    {
        var tempRoot = CreateTempDirectory();
        try
        {
            var vaultPath = Path.Combine(tempRoot, "retention.vault");
            var sourceDir = Path.Combine(tempRoot, "Source");
            var restoreDir = Path.Combine(tempRoot, "Restore");
            Directory.CreateDirectory(sourceDir);
            for (var index = 0; index < 100; index++)
            {
                File.WriteAllText(
                    Path.Combine(sourceDir, $"file-{index:D3}.txt"),
                    $"original-{index}");
            }

            using (VaultStore.Create(vaultPath, StrongPassword.AsMemory()))
            {
            }

            using var session = VaultStore.Open(vaultPath, StrongPassword.AsMemory());
            var mapping = new ProjectBackupMapping(
                Guid.NewGuid(),
                "TimeRetention",
                sourceDir,
                "projects/time-retention",
                ProjectBackupMapping.DefaultExclusions,
                RetentionCount: 3);
            var timeProvider = new MutableTimeProvider(
                new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
            ProjectBackupService.SaveMapping(session, mapping);
            var first = ProjectBackupService.SnapshotFolder(session, mapping, timeProvider);

            timeProvider.Advance(TimeSpan.FromDays(2));
            for (var snapshot = 0; snapshot < 30; snapshot++)
            {
                for (var file = 0; file < 20; file++)
                {
                    File.WriteAllText(
                        Path.Combine(sourceDir, $"file-{file:D3}.txt"),
                        $"changed-{snapshot}-{file}");
                }

                ProjectBackupService.SnapshotFolder(session, mapping, timeProvider);
                timeProvider.Advance(TimeSpan.FromSeconds(20));
            }

            var manifest = ProjectBackupService.ReadManifest(session);
            Assert.Contains(manifest.History, generation => generation.Generation == first.Generation);

            ProjectBackupService.RestoreFolder(
                session,
                mapping.TargetVaultPrefix,
                restoreDir,
                snapshotGeneration: first.Generation);
            for (var index = 0; index < 20; index++)
            {
                Assert.Equal(
                    $"original-{index}",
                    File.ReadAllText(Path.Combine(restoreDir, $"file-{index:D3}.txt")));
            }
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void Retention_ShouldHoldCleanup_WhenMostFilesChangeAtOnce()
    {
        var tempRoot = CreateTempDirectory();
        try
        {
            var vaultPath = Path.Combine(tempRoot, "retention-hold.vault");
            var sourceDir = Path.Combine(tempRoot, "Source");
            var restoreDir = Path.Combine(tempRoot, "Restore");
            Directory.CreateDirectory(sourceDir);
            for (var index = 0; index < 50; index++)
            {
                File.WriteAllText(
                    Path.Combine(sourceDir, $"file-{index:D3}.txt"),
                    $"original-{index}");
            }

            using (VaultStore.Create(vaultPath, StrongPassword.AsMemory()))
            {
            }

            using var session = VaultStore.Open(vaultPath, StrongPassword.AsMemory());
            var mapping = new ProjectBackupMapping(
                Guid.NewGuid(),
                "RetentionHold",
                sourceDir,
                "projects/retention-hold",
                ProjectBackupMapping.DefaultExclusions,
                RetentionCount: 3);
            var timeProvider = new MutableTimeProvider(
                new DateTimeOffset(2026, 2, 10, 10, 0, 0, TimeSpan.Zero));
            ProjectBackupService.SaveMapping(session, mapping);
            var first = ProjectBackupService.SnapshotFolder(session, mapping, timeProvider);

            for (var snapshot = 0; snapshot < 15; snapshot++)
            {
                for (var file = 0; file < 50; file++)
                {
                    File.WriteAllText(
                        Path.Combine(sourceDir, $"file-{file:D3}.txt"),
                        $"changed-{snapshot}-{file}");
                }

                timeProvider.Advance(TimeSpan.FromMinutes(1));
                ProjectBackupService.SnapshotFolder(session, mapping, timeProvider);
            }

            var heldManifest = ProjectBackupService.ReadManifest(session);
            Assert.Contains(mapping.MappingId, heldManifest.RetentionCleanupHeldMappingIds);
            Assert.Contains(heldManifest.History, generation => generation.Generation == first.Generation);
            ProjectBackupService.RestoreFolder(
                session,
                mapping.TargetVaultPrefix,
                restoreDir,
                snapshotGeneration: first.Generation);
            Assert.Equal("original-0", File.ReadAllText(Path.Combine(restoreDir, "file-000.txt")));

            ProjectBackupService.ResumeRetention(session, mapping.MappingId, timeProvider);
            var resumedManifest = ProjectBackupService.ReadManifest(session);
            Assert.DoesNotContain(mapping.MappingId, resumedManifest.RetentionCleanupHeldMappingIds);
            Assert.DoesNotContain(resumedManifest.History, generation => generation.Generation == first.Generation);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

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
    public void RestoreFolder_ShouldRecreateEmptyDirectories()
    {
        var tempRoot = CreateTempDirectory();
        try
        {
            var vaultPath = Path.Combine(tempRoot, "project.vault");
            var sourceDir = Path.Combine(tempRoot, "Source");
            Directory.CreateDirectory(Path.Combine(sourceDir, "empty", "nested"));

            using (var created = VaultStore.Create(vaultPath, StrongPassword.AsMemory()))
            {
                Assert.NotEmpty(created.GetRecoveryToken());
            }

            using var session = VaultStore.Open(vaultPath, StrongPassword.AsMemory());
            var mapping = new ProjectBackupMapping(
                Guid.NewGuid(),
                "EmptyDirectories",
                sourceDir,
                "projects/empty-directories",
                ["bin"]);
            ProjectBackupService.SaveMapping(session, mapping);
            var snapshot = ProjectBackupService.SnapshotFolder(session, mapping);

            var destination = Path.Combine(tempRoot, "Restore");
            ProjectBackupService.RestoreFolder(session, mapping.TargetVaultPrefix, destination);

            Assert.True(Directory.Exists(Path.Combine(destination, "empty")));
            Assert.True(Directory.Exists(Path.Combine(destination, "empty", "nested")));

            var historyDestination = Path.Combine(tempRoot, "RestoreHistory");
            ProjectBackupService.RestoreFolder(
                session,
                mapping.TargetVaultPrefix,
                historyDestination,
                snapshotGeneration: snapshot.Generation);
            Assert.True(Directory.Exists(Path.Combine(historyDestination, "empty", "nested")));
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void SnapshotFolder_ShouldCreateGeneration_WhenOnlyEmptyDirectoryWasAdded()
    {
        var tempRoot = CreateTempDirectory();
        try
        {
            var vaultPath = Path.Combine(tempRoot, "project.vault");
            var sourceDir = Path.Combine(tempRoot, "Source");
            Directory.CreateDirectory(sourceDir);
            File.WriteAllText(Path.Combine(sourceDir, "existing.txt"), "v1");

            using (var created = VaultStore.Create(vaultPath, StrongPassword.AsMemory()))
            {
                Assert.NotEmpty(created.GetRecoveryToken());
            }

            using var session = VaultStore.Open(vaultPath, StrongPassword.AsMemory());
            var mapping = new ProjectBackupMapping(
                Guid.NewGuid(),
                "EmptyDirectoryChange",
                sourceDir,
                "projects/empty-directory-change",
                ["bin"]);
            ProjectBackupService.SaveMapping(session, mapping);
            var first = ProjectBackupService.SnapshotFolder(session, mapping);

            Directory.CreateDirectory(Path.Combine(sourceDir, "new-empty", "nested"));
            var second = ProjectBackupService.SnapshotFolder(session, mapping);

            Assert.NotEqual(first.Generation, second.Generation);
            var destination = Path.Combine(tempRoot, "Restore");
            ProjectBackupService.RestoreFolder(session, mapping.TargetVaultPrefix, destination);
            Assert.True(Directory.Exists(Path.Combine(destination, "new-empty", "nested")));
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void ReadManifest_ShouldReadVersion1AndUpgradeOnNextSnapshot()
    {
        var tempRoot = CreateTempDirectory();
        try
        {
            var vaultPath = Path.Combine(tempRoot, "project.vault");
            var sourceDir = Path.Combine(tempRoot, "Source");
            Directory.CreateDirectory(sourceDir);
            File.WriteAllText(Path.Combine(sourceDir, "important.txt"), "v1");

            using (var created = VaultStore.Create(vaultPath, StrongPassword.AsMemory()))
            {
                Assert.NotEmpty(created.GetRecoveryToken());
            }

            using var session = VaultStore.Open(vaultPath, StrongPassword.AsMemory());
            var mapping = new ProjectBackupMapping(
                Guid.Parse("11111111-2222-3333-4444-555555555555"),
                "Fixture",
                sourceDir,
                "projects/fixture",
                ["bin"]);
            session.Write("proj-febb90c9ab474683ac9422dcfa7c038a", "v1"u8.ToArray());
            session.Write(ProjectBackupManifest.EntryName, Encoding.UTF8.GetBytes(Version1ManifestJson));

            var manifest = ProjectBackupService.ReadManifest(session);
            Assert.Equal(1, manifest.Version);
            Assert.Equal("projects/fixture/important.txt", Assert.Single(manifest.Files).LogicalPath);

            ProjectBackupService.SnapshotFolder(session, mapping);

            var bytes = session.Read(ProjectBackupManifest.EntryName);
            try
            {
                using var document = JsonDocument.Parse(bytes);
                Assert.Equal(2, document.RootElement.GetProperty("version").GetInt32());
            }
            finally
            {
                CryptographicOperations.ZeroMemory(bytes);
            }
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void ReadManifest_ShouldRejectNewerVersion()
    {
        var tempRoot = CreateTempDirectory();
        try
        {
            var vaultPath = Path.Combine(tempRoot, "project.vault");
            using (var created = VaultStore.Create(vaultPath, StrongPassword.AsMemory()))
            {
                Assert.NotEmpty(created.GetRecoveryToken());
            }

            using var session = VaultStore.Open(vaultPath, StrongPassword.AsMemory());
            session.Write(
                ProjectBackupManifest.EntryName,
                """{"version":3,"mappings":[],"records":[],"files":[],"directories":[],"history":[]}"""u8.ToArray());

            var exception = Assert.ThrowsAny<VaultException>(() => ProjectBackupService.ReadManifest(session));
            Assert.Contains("newer version", exception.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void Manifest_ShouldStoreEachFileRecordOnce()
    {
        var tempRoot = CreateTempDirectory();
        try
        {
            var vaultPath = Path.Combine(tempRoot, "project.vault");
            var sourceDir = Path.Combine(tempRoot, "Source");
            Directory.CreateDirectory(sourceDir);
            for (var index = 0; index < 200; index++)
            {
                File.WriteAllText(Path.Combine(sourceDir, $"file-{index:D3}.txt"), $"initial-{index}");
            }

            using (var created = VaultStore.Create(vaultPath, StrongPassword.AsMemory()))
            {
                Assert.NotEmpty(created.GetRecoveryToken());
            }

            using var session = VaultStore.Open(vaultPath, StrongPassword.AsMemory());
            var mapping = new ProjectBackupMapping(
                Guid.NewGuid(),
                "CompactHistory",
                sourceDir,
                "projects/compact-history",
                ["bin"],
                RetentionCount: 20);
            ProjectBackupService.SaveMapping(session, mapping);
            ProjectBackupService.SnapshotFolder(session, mapping);

            var firstManifest = session.Read(ProjectBackupManifest.EntryName);
            var singleGenerationSize = firstManifest.Length;
            CryptographicOperations.ZeroMemory(firstManifest);

            for (var generation = 0; generation < 10; generation++)
            {
                var filePath = Path.Combine(sourceDir, $"file-{generation:D3}.txt");
                File.WriteAllText(filePath, $"updated-{generation}");
                ProjectBackupService.SnapshotFolder(session, mapping);
            }

            var historyManifest = session.Read(ProjectBackupManifest.EntryName);
            try
            {
                Assert.True(historyManifest.Length <= singleGenerationSize * 2);
                using var document = JsonDocument.Parse(historyManifest);
                var root = document.RootElement;
                var records = root.GetProperty("records");
                var currentFiles = root.GetProperty("files");
                var history = root.GetProperty("history");
                Assert.Equal(210, records.GetArrayLength());
                Assert.Equal(200, currentFiles.GetArrayLength());
                Assert.Equal(11, history.GetArrayLength());
                Assert.All(history.EnumerateArray(), generation =>
                    Assert.Equal(200, generation.GetProperty("files").GetArrayLength()));
            }
            finally
            {
                CryptographicOperations.ZeroMemory(historyManifest);
            }
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void SnapshotAndRestore_ShouldProduceWorkingGitRepository()
    {
        var tempRoot = CreateTempDirectory();
        try
        {
            var sourceDir = Path.Combine(tempRoot, "Repository");
            Directory.CreateDirectory(sourceDir);
            RunGit(sourceDir, "init", "-b", "main");

            var readmePath = Path.Combine(sourceDir, "README.txt");
            File.WriteAllText(readmePath, "initial");
            RunGit(sourceDir, "add", ".");
            RunGit(
                sourceDir,
                "-c",
                "commit.gpgsign=false",
                "-c",
                "user.name=Atlasum Tests",
                "-c",
                "user.email=atlasum-tests@example.invalid",
                "commit",
                "-m",
                "initial");

            var largeFilePath = Path.Combine(sourceDir, "large.bin");
            File.WriteAllBytes(largeFilePath, RandomNumberGenerator.GetBytes(18 * 1024 * 1024));
            RunGit(sourceDir, "add", ".");
            RunGit(
                sourceDir,
                "-c",
                "commit.gpgsign=false",
                "-c",
                "user.name=Atlasum Tests",
                "-c",
                "user.email=atlasum-tests@example.invalid",
                "commit",
                "-m",
                "large object");
            RunGit(sourceDir, "branch", "feature/bin");
            RunGit(sourceDir, "branch", "feature/ok");
            RunGit(sourceDir, "gc");

            var packDirectory = Path.Combine(sourceDir, ".git", "objects", "pack");
            Assert.Contains(
                Directory.EnumerateFiles(packDirectory, "*.pack"),
                path => new FileInfo(path).Length > 16L * 1024 * 1024);
            File.Delete(largeFilePath);

            var expectedHead = RunGit(sourceDir, "rev-parse", "HEAD");
            var expectedRefs = RunGit(sourceDir, "for-each-ref", "--format=%(refname)");
            Assert.Contains("refs/heads/feature/bin", expectedRefs, StringComparison.Ordinal);
            Assert.Contains("refs/heads/feature/ok", expectedRefs, StringComparison.Ordinal);

            var vaultPath = Path.Combine(tempRoot, "project.vault");
            using (var created = VaultStore.Create(vaultPath, StrongPassword.AsMemory()))
            {
                Assert.NotEmpty(created.GetRecoveryToken());
            }

            using var session = VaultStore.Open(vaultPath, StrongPassword.AsMemory());
            var mapping = new ProjectBackupMapping(
                Guid.NewGuid(),
                "GitRepository",
                sourceDir,
                "projects/git-repository",
                ProjectBackupMapping.DefaultExclusions);
            ProjectBackupService.SaveMapping(session, mapping);
            var snapshot = ProjectBackupService.SnapshotFolder(session, mapping);
            Assert.Empty(snapshot.Errors);

            var restoreDir = Path.Combine(tempRoot, "RestoredRepository");
            var restore = ProjectBackupService.RestoreFolder(
                session,
                mapping.TargetVaultPrefix,
                restoreDir);
            Assert.Empty(restore.Errors);
            RunGit(restoreDir, "fsck", "--full");
            Assert.Equal(expectedHead, RunGit(restoreDir, "rev-parse", "HEAD"));
            Assert.Equal(expectedRefs, RunGit(restoreDir, "for-each-ref", "--format=%(refname)"));
        }
        finally
        {
            DeleteTestDirectory(tempRoot);
        }
    }

    [Fact]
    public void SnapshotFolder_ShouldReportIncompleteGitRepository_WhenMetadataFileExceeds64MiB()
    {
        var tempRoot = CreateTempDirectory();
        try
        {
            var sourceDir = Path.Combine(tempRoot, "Repository");
            var packDirectory = Path.Combine(sourceDir, ".git", "objects", "pack");
            Directory.CreateDirectory(packDirectory);
            using (var oversizedPack = new FileStream(
                       Path.Combine(packDirectory, "oversized.pack"),
                       FileMode.CreateNew,
                       FileAccess.Write,
                       FileShare.None))
            {
                oversizedPack.SetLength(64L * 1024 * 1024 + 1);
            }

            var vaultPath = Path.Combine(tempRoot, "project.vault");
            using (var created = VaultStore.Create(vaultPath, StrongPassword.AsMemory()))
            {
                Assert.NotEmpty(created.GetRecoveryToken());
            }

            using var session = VaultStore.Open(vaultPath, StrongPassword.AsMemory());
            var mapping = new ProjectBackupMapping(
                Guid.NewGuid(),
                "GitRepository",
                sourceDir,
                "projects/git-repository",
                ProjectBackupMapping.DefaultExclusions);
            ProjectBackupService.SaveMapping(session, mapping);

            var snapshot = ProjectBackupService.SnapshotFolder(session, mapping);

            Assert.Contains(
                snapshot.Errors,
                error => error.Contains(
                    "repozytorium git nie będzie kompletne w tej kopii",
                    StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void SnapshotFolder_ShouldNotFollowDirectoryLinks()
    {
        var tempRoot = CreateTempDirectory();
        var sourceDir = Path.Combine(tempRoot, "Source");
        var linkPath = Path.Combine(sourceDir, "self-loop");
        var sourceAliasPath = Path.Combine(tempRoot, "SourceAlias");
        try
        {
            Directory.CreateDirectory(sourceDir);
            File.WriteAllText(Path.Combine(sourceDir, "important.txt"), "keep");
            CreateDirectoryLink(linkPath, sourceDir, tempRoot);

            var vaultPath = Path.Combine(tempRoot, "project.vault");
            using (var created = VaultStore.Create(vaultPath, StrongPassword.AsMemory()))
            {
                Assert.NotEmpty(created.GetRecoveryToken());
            }

            using var session = VaultStore.Open(vaultPath, StrongPassword.AsMemory());
            var mapping = new ProjectBackupMapping(
                Guid.NewGuid(),
                "LinkedSource",
                sourceDir,
                "projects/linked-source",
                ProjectBackupMapping.DefaultExclusions);
            ProjectBackupService.SaveMapping(session, mapping);

            var snapshot = ProjectBackupService.SnapshotFolder(session, mapping);

            Assert.Equal(1, snapshot.AddedCount);
            Assert.Empty(snapshot.Errors);
            Assert.Equal("self-loop", Assert.Single(snapshot.SkippedLinks));

            CreateDirectoryLink(sourceAliasPath, sourceDir, tempRoot);
            var aliasMapping = mapping with
            {
                MappingId = Guid.NewGuid(),
                Name = "LinkedSourceAlias",
                SourceFolderPath = sourceAliasPath,
                TargetVaultPrefix = "projects/linked-source-alias"
            };
            ProjectBackupService.SaveMapping(session, aliasMapping);
            var aliasSnapshot = ProjectBackupService.SnapshotFolder(session, aliasMapping);
            Assert.Equal(1, aliasSnapshot.AddedCount);
            Assert.Empty(aliasSnapshot.Errors);
            Assert.Equal("self-loop", Assert.Single(aliasSnapshot.SkippedLinks));
        }
        finally
        {
            if (Directory.Exists(sourceAliasPath) || File.Exists(sourceAliasPath))
            {
                Directory.Delete(sourceAliasPath);
            }

            if (Directory.Exists(linkPath) || File.Exists(linkPath))
            {
                Directory.Delete(linkPath);
            }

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

    private static void DeleteTestDirectory(string path)
    {
        if (!Directory.Exists(path))
        {
            return;
        }

        foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        foreach (var directory in Directory.EnumerateDirectories(
                     path,
                     "*",
                     SearchOption.AllDirectories)
                 .Reverse())
        {
            File.SetAttributes(directory, FileAttributes.Normal);
        }

        Directory.Delete(path, recursive: true);
    }

    private sealed class MutableTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        private DateTimeOffset _utcNow = utcNow;

        public override DateTimeOffset GetUtcNow() => _utcNow;

        public void Advance(TimeSpan duration)
        {
            _utcNow = _utcNow.Add(duration);
        }
    }

    private static string RunGit(string workingDirectory, params string[] arguments)
    {
        var startInfo = new ProcessStartInfo("git")
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Could not start git.");
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, $"git {string.Join(' ', arguments)} failed: {error}");
        return output.Trim();
    }

    private static void CreateDirectoryLink(string linkPath, string targetPath, string workingDirectory)
    {
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(linkPath, targetPath);
            return;
        }

        var startInfo = new ProcessStartInfo("cmd.exe")
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        startInfo.ArgumentList.Add("/c");
        startInfo.ArgumentList.Add("mklink");
        startInfo.ArgumentList.Add("/J");
        startInfo.ArgumentList.Add(linkPath);
        startInfo.ArgumentList.Add(targetPath);
        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Could not start cmd.exe.");
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, $"mklink failed: {output}{error}");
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
