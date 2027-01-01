using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Atlasum.Application.Backup;
using Atlasum.Infrastructure.Restic;

namespace Atlasum.Restic.Tests;

public sealed class ResticBackupEngineTests
{
    private const string Password = "Atlasum-Restic-Synthetic-Password-2026!";
    private const string WrongPassword = "Atlasum-Restic-Wrong-Password-2026!";

    [ResticFact]
    public async Task Backup_ShouldPublishProgressAndSummary()
    {
        await using var fixture = await ResticFixture.CreateAsync();
        var source = Path.Combine(fixture.Root, "Source");
        Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "changed.txt"), "synthetic backup progress");
        var engine = fixture.CreateEngine();
        var reports = new List<BackupProgress>();
        engine.ProgressChanged += report => reports.Add(report);

        var result = await engine.BackupAsync(
            new BackupRequest("primary", source),
            CancellationToken.None);

        Assert.Equal(BackupOperationState.Complete, result.State);
        Assert.Contains(reports, report => report.State == BackupProgressState.Running);
        var summary = Assert.Single(reports.Where(report =>
            report.State == BackupProgressState.Complete));
        Assert.Equal(result.SnapshotId, summary.SnapshotId);
        Assert.True(summary.FilesDone > 0);
        Assert.True(summary.BytesDone > 0);
        Assert.Equal(BackupProgressDirection.Upload, summary.Direction);
    }

    [ResticFact]
    public async Task Restore_ShouldPublishDownloadProgressAndSummary()
    {
        await using var fixture = await ResticFixture.CreateAsync();
        var source = Path.Combine(fixture.Root, "Source");
        Directory.CreateDirectory(source);
        File.WriteAllBytes(
            Path.Combine(source, "synthetic.bin"),
            RandomNumberGenerator.GetBytes(8 * 1024 * 1024));
        var engine = fixture.CreateEngine();
        var backup = await engine.BackupAsync(
            new BackupRequest("primary", source),
            CancellationToken.None);
        var reports = new List<BackupProgress>();
        engine.ProgressChanged += report => reports.Add(report);
        var destination = Path.Combine(fixture.Root, "Restore");

        var result = await engine.RestoreAsync(
            new RestoreRequest(
                "primary",
                backup.SnapshotId!,
                source,
                destination),
            CancellationToken.None);

        Assert.Equal(BackupOperationState.Complete, result.State);
        Assert.Contains(reports, report =>
            report.Direction == BackupProgressDirection.Download &&
            report.State == BackupProgressState.Running);
        var summary = Assert.Single(reports.Where(report =>
            report.Direction == BackupProgressDirection.Download &&
            report.State == BackupProgressState.Complete));
        Assert.True(summary.FilesDone > 0);
        Assert.True(summary.BytesDone > 0);
    }

    [WindowsFact]
    public async Task WindowsCredentialSource_ShouldStoreReadAndDeleteSyntheticPassword()
    {
        var repositoryId = $"test-{Guid.NewGuid():N}";
        var source = new WindowsCredentialManagerResticPasswordSource();
        try
        {
            source.SetPassword(repositoryId, Password);

            var password = await source.GetPasswordAsync(
                repositoryId,
                CancellationToken.None);

            Assert.Equal(Password, password);
        }
        finally
        {
            WindowsCredentialManagerResticPasswordSource.DeletePassword(repositoryId);
        }

        await Assert.ThrowsAsync<KeyNotFoundException>(
            async () => await source.GetPasswordAsync(
                repositoryId,
                CancellationToken.None));
    }

    [Fact]
    public void Parser_ShouldIgnoreUnknownFieldsAndMessageTypes()
    {
        var result = ResticJsonParser.ParseBackup(
            [
                """{"message_type":"future_event","future":"ignored"}""",
                """{"message_type":"summary","snapshot_id":"abc123","future":42}"""
            ],
            [],
            0);

        Assert.Equal(BackupOperationState.Complete, result.State);
        Assert.Equal("abc123", result.SnapshotId);
        Assert.Empty(result.Problems);
    }

    [Fact]
    public void Parser_ShouldKeepSnapshotAndNamedProblem_ForIncompleteBackup()
    {
        var result = ResticJsonParser.ParseBackup(
            ["""{"message_type":"summary","snapshot_id":"partial123"}"""],
            ["""{"message_type":"error","item":"documents/locked.docx","error":"access denied"}"""],
            3);

        Assert.Equal(BackupOperationState.Incomplete, result.State);
        Assert.Equal("partial123", result.SnapshotId);
        Assert.Equal(["documents/locked.docx"], result.Problems);
    }

    [ResticFact]
    public async Task PreviewRetention_ShouldKeepLatestAndPlanOlderRemoval()
    {
        await using var fixture = await ResticFixture.CreateAsync();
        var source = Path.Combine(fixture.Root, "Source");
        Directory.CreateDirectory(source);
        var sourceFile = Path.Combine(source, "synthetic.txt");
        var engine = fixture.CreateEngine();

        File.WriteAllText(sourceFile, "first");
        var first = await engine.BackupAsync(
            new BackupRequest("primary", source),
            CancellationToken.None);
        File.WriteAllText(sourceFile, "second");
        await Task.Delay(10);
        var second = await engine.BackupAsync(
            new BackupRequest("primary", source),
            CancellationToken.None);

        var plan = await engine.PreviewRetentionAsync(
            "primary",
            new BackupRetentionPolicy(KeepLast: 1),
            CancellationToken.None);

        Assert.Contains(second.SnapshotId, plan.SnapshotsToKeep);
        Assert.Contains(first.SnapshotId, plan.SnapshotsToRemove);
    }

    [ResticFact]
    public async Task ApplyRetention_ShouldRequireExactReviewedPlan()
    {
        await using var fixture = await ResticFixture.CreateAsync();
        var source = Path.Combine(fixture.Root, "Source");
        Directory.CreateDirectory(source);
        var sourceFile = Path.Combine(source, "synthetic.txt");
        var engine = fixture.CreateEngine();

        File.WriteAllText(sourceFile, "first");
        await engine.BackupAsync(
            new BackupRequest("primary", source),
            CancellationToken.None);
        File.WriteAllText(sourceFile, "second");
        await Task.Delay(10);
        await engine.BackupAsync(
            new BackupRequest("primary", source),
            CancellationToken.None);
        var policy = new BackupRetentionPolicy(KeepLast: 1);
        var plan = await engine.PreviewRetentionAsync(
            "primary",
            policy,
            CancellationToken.None);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => engine.ApplyRetentionAsync(
                "primary",
                policy,
                ["not-the-reviewed-snapshot"],
                CancellationToken.None));
        Assert.Equal(2, (await engine.ListSnapshotsAsync("primary")).Count);

        var result = await engine.ApplyRetentionAsync(
            "primary",
            policy,
            plan.SnapshotsToRemove,
            CancellationToken.None);

        Assert.Equal(BackupOperationState.Complete, result.State);
        Assert.Single(await engine.ListSnapshotsAsync("primary"));
    }

    [ResticFact]
    public async Task Backup_ShouldHoldRetention_WhenMoreThanThirtyPercentOfFilesChange()
    {
        await using var fixture = await ResticFixture.CreateAsync();
        var source = Path.Combine(fixture.Root, "Source");
        Directory.CreateDirectory(source);
        for (var index = 0; index < 10; index++)
        {
            File.WriteAllText(
                Path.Combine(source, $"file-{index}.txt"),
                $"baseline-{index}");
        }

        var engine = fixture.CreateEngine();
        var first = await engine.BackupAsync(
            new BackupRequest("primary", source),
            CancellationToken.None);
        Assert.Equal(BackupOperationState.Complete, first.State);

        for (var index = 0; index < 4; index++)
        {
            File.Delete(Path.Combine(source, $"file-{index}.txt"));
        }

        var second = await engine.BackupAsync(
            new BackupRequest("primary", source),
            CancellationToken.None);

        Assert.Equal(BackupOperationState.Complete, second.State);
        Assert.Contains(
            second.Problems,
            problem => problem.Contains(
                "Mass-change safeguard held retention",
                StringComparison.Ordinal));
    }

    [ResticFact]
    public async Task Backup_ShouldNotHoldRetention_WhenExactlyThirtyPercentOfFilesChange()
    {
        await using var fixture = await ResticFixture.CreateAsync();
        var source = Path.Combine(fixture.Root, "Source");
        Directory.CreateDirectory(source);
        for (var index = 0; index < 10; index++)
        {
            File.WriteAllText(
                Path.Combine(source, $"file-{index}.txt"),
                $"baseline-{index}");
        }

        var engine = fixture.CreateEngine();
        var first = await engine.BackupAsync(
            new BackupRequest("primary", source),
            CancellationToken.None);
        Assert.Equal(BackupOperationState.Complete, first.State);

        for (var index = 0; index < 3; index++)
        {
            File.Delete(Path.Combine(source, $"file-{index}.txt"));
        }

        var second = await engine.BackupAsync(
            new BackupRequest("primary", source),
            CancellationToken.None);

        Assert.Equal(BackupOperationState.Complete, second.State);
        Assert.DoesNotContain(
            second.Problems,
            problem => problem.Contains(
                "Mass-change safeguard",
                StringComparison.Ordinal));
    }

    [ResticFact]
    public async Task InitializeAndCheckRepository_ShouldComplete()
    {
        await using var fixture = await ResticFixture.CreateAsync(initialize: false);
        var engine = fixture.CreateEngine();

        var initialized = await engine.InitializeRepositoryAsync(
            "primary",
            CancellationToken.None);
        var checkedRepository = await engine.CheckRepositoryAsync(
            "primary",
            CancellationToken.None);

        Assert.Equal(BackupOperationState.Complete, initialized.State);
        Assert.Equal(BackupOperationState.Complete, checkedRepository.State);
    }

    [ResticFact]
    public async Task BackupAndRestore_ShouldReturnIdenticalTree()
    {
        await using var fixture = await ResticFixture.CreateAsync();
        var source = Path.Combine(fixture.Root, "Dane", "Żółw z polską nazwą");
        Directory.CreateDirectory(Path.Combine(source, "pusty-katalog"));
        File.WriteAllText(Path.Combine(source, "załącznik-ąę.txt"), "synthetic private archive", Encoding.UTF8);
        File.WriteAllText(Path.Combine(source, "binary.bin"), "synthetic binary", Encoding.UTF8);

        RunGit(source, "init");
        RunGit(source, "config", "user.name", "Atlasum Restic Test");
        RunGit(source, "config", "user.email", "restic-test@example.invalid");
        RunGit(source, "config", "commit.gpgsign", "false");
        RunGit(source, "add", ".");
        RunGit(source, "commit", "-m", "synthetic baseline");
        RunGit(source, "branch", "feature/bin");

        var engine = fixture.CreateEngine();
        var backup = await engine.BackupAsync(
            new BackupRequest("primary", source),
            CancellationToken.None);

        Assert.Equal(BackupOperationState.Complete, backup.State);
        Assert.False(string.IsNullOrWhiteSpace(backup.SnapshotId));
        var snapshots = await engine.ListSnapshotsAsync("primary", CancellationToken.None);
        Assert.Contains(snapshots, snapshot => snapshot.Id == backup.SnapshotId);

        var restore = Path.Combine(fixture.Root, "Restored");
        var result = await engine.RestoreAsync(
            new RestoreRequest(
                "primary",
                backup.SnapshotId!,
                source,
                restore),
            CancellationToken.None);

        Assert.Equal(BackupOperationState.Complete, result.State);
        AssertTreesEqual(source, restore);
        Assert.Equal(0, RunGitExitCode(restore, "fsck", "--full"));
    }

    [ResticFact]
    public async Task VerifyLatest_ShouldCheckHashesAndGitIntegrity()
    {
        await using var fixture = await ResticFixture.CreateAsync();
        var source = Path.Combine(fixture.Root, "Source");
        Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "synthetic.txt"), "original");
        RunGit(source, "init");
        RunGit(source, "config", "user.name", "Atlasum Restic Verify");
        RunGit(source, "config", "user.email", "verify@example.invalid");
        RunGit(source, "add", ".");
        RunGit(
            source,
            "-c",
            "commit.gpgsign=false",
            "-c",
            "user.name=Atlasum Restic Verify",
            "-c",
            "user.email=verify@example.invalid",
            "commit",
            "-m",
            "synthetic verify");
        var engine = fixture.CreateEngine();
        var backup = await engine.BackupAsync(
            new BackupRequest("primary", source),
            CancellationToken.None);
        var verificationRoot = Path.Combine(fixture.Root, "Verification");
        var verifier = new ResticBackupVerificationService(
            engine,
            verificationRoot);

        var protectedResult = await verifier.VerifyLatestAsync(
            "primary",
            source,
            CancellationToken.None);
        Assert.True(protectedResult.IsProtected);
        Assert.Equal(backup.SnapshotId, protectedResult.SnapshotId);
        Assert.Empty(protectedResult.Errors);
        Assert.True(protectedResult.VerifiedFileCount > 0);

        File.WriteAllText(Path.Combine(source, "synthetic.txt"), "changed");
        var unprotectedResult = await verifier.VerifyLatestAsync(
            "primary",
            source,
            CancellationToken.None);
        Assert.False(unprotectedResult.IsProtected);
        Assert.Contains(
            unprotectedResult.Errors,
            error => error.Contains("SHA-256 mismatch", StringComparison.Ordinal));
        Assert.Empty(Directory.GetFileSystemEntries(verificationRoot));
    }

    [ResticFact]
    public async Task VerifyLatest_ShouldDetectMissingAndUnexpectedFiles()
    {
        await using var fixture = await ResticFixture.CreateAsync();
        var source = Path.Combine(fixture.Root, "Source");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(Path.Combine(source, "empty-directory"));
        File.WriteAllText(Path.Combine(source, "snapshotted.txt"), "snapshotted");

        var engine = fixture.CreateEngine();
        var backup = await engine.BackupAsync(
            new BackupRequest("primary", source),
            CancellationToken.None);
        Assert.Equal(BackupOperationState.Complete, backup.State);

        File.Delete(Path.Combine(source, "snapshotted.txt"));
        File.WriteAllText(Path.Combine(source, "unexpected.txt"), "changed after snapshot");

        var verifier = new ResticBackupVerificationService(
            engine,
            Path.Combine(fixture.Root, "Verification"));
        var result = await verifier.VerifyLatestAsync(
            "primary",
            source,
            CancellationToken.None);

        Assert.False(result.IsProtected);
        Assert.Contains(
            result.Errors,
            error => error.Contains("Source file absent in restore: unexpected.txt", StringComparison.Ordinal));
        Assert.Contains(
            result.Errors,
            error => error.Contains("Unexpected file in restore: snapshotted.txt", StringComparison.Ordinal));
    }

    [WindowsResticFact]
    public async Task Backup_ShouldReportIncompleteAndNameFile_WhenFileIsLocked()
    {
        await using var fixture = await ResticFixture.CreateAsync();
        var source = Path.Combine(fixture.Root, "Source");
        Directory.CreateDirectory(source);
        var lockedPath = Path.Combine(source, "locked.txt");
        File.WriteAllText(lockedPath, "locked synthetic file");

        using var locked = new FileStream(
            lockedPath,
            FileMode.Open,
            FileAccess.ReadWrite,
            FileShare.None);
        var result = await fixture.CreateEngine().BackupAsync(
            new BackupRequest("primary", source),
            CancellationToken.None);

        Assert.Equal(BackupOperationState.Incomplete, result.State);
        Assert.Contains(result.Problems, problem =>
            problem.Contains("locked.txt", StringComparison.OrdinalIgnoreCase));
    }

    [ResticFact]
    public async Task Backup_ShouldFailWithWrongPassword()
    {
        await using var fixture = await ResticFixture.CreateAsync();
        var source = Path.Combine(fixture.Root, "Source");
        Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "synthetic.txt"), "data");

        var result = await fixture.CreateEngine(WrongPassword).BackupAsync(
            new BackupRequest("primary", source),
            CancellationToken.None);

        Assert.Equal(BackupOperationState.Failed, result.State);
        Assert.Equal(BackupFailureReason.WrongPassword, result.FailureReason);
    }

    [ResticFact]
    public async Task Restore_ShouldWork_WithEmptyCache()
    {
        await using var fixture = await ResticFixture.CreateAsync();
        var source = Path.Combine(fixture.Root, "Source");
        Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "synthetic.txt"), "data from another computer");
        RunGit(source, "init", "-b", "main");
        RunGit(source, "config", "user.name", "Atlasum Restic Restore Test");
        RunGit(source, "config", "user.email", "restic-restore-test@example.invalid");
        RunGit(source, "add", ".");
        RunGit(source, "commit", "-m", "synthetic clean-profile restore");
        RunGit(source, "branch", "feature/bin");
        var backup = await fixture.CreateEngine().BackupAsync(
            new BackupRequest("primary", source),
            CancellationToken.None);
        Assert.Equal(BackupOperationState.Complete, backup.State);

        var emptyCache = Path.Combine(fixture.Root, "FreshCache");
        Directory.CreateDirectory(emptyCache);
        var freshEngine = fixture.CreateEngine(cacheDirectory: emptyCache);
        var restore = Path.Combine(fixture.Root, "FreshRestore");
        var result = await freshEngine.RestoreAsync(
            new RestoreRequest("primary", backup.SnapshotId!, source, restore),
            CancellationToken.None);

        Assert.Equal(BackupOperationState.Complete, result.State);
        AssertTreesEqual(source, restore);
        Assert.Equal(0, RunGitExitCode(restore, "fsck", "--full"));
        Assert.Equal(
            RunGit(source, "rev-parse", "HEAD"),
            RunGit(restore, "rev-parse", "HEAD"));
    }

    private static void AssertTreesEqual(string expectedRoot, string actualRoot)
    {
        var expectedDirectories = Directory.EnumerateDirectories(expectedRoot, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(expectedRoot, path))
            .Order(StringComparer.Ordinal)
            .ToArray();
        var actualDirectories = Directory.EnumerateDirectories(actualRoot, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(actualRoot, path))
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(expectedDirectories, actualDirectories);

        var expectedFiles = Directory.EnumerateFiles(expectedRoot, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(expectedRoot, path))
            .Order(StringComparer.Ordinal)
            .ToArray();
        var actualFiles = Directory.EnumerateFiles(actualRoot, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(actualRoot, path))
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(expectedFiles, actualFiles);
        foreach (var relativePath in expectedFiles)
        {
            Assert.Equal(
                Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(expectedRoot, relativePath)))),
                Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(actualRoot, relativePath)))));
        }
    }

    private static string RunGit(string workingDirectory, params string[] arguments)
    {
        var result = RunGitProcess(workingDirectory, arguments);
        Assert.True(
            result.ExitCode == 0,
            $"git {string.Join(' ', arguments)} failed: {result.StandardError}");
        return result.StandardOutput.TrimEnd();
    }

    private static int RunGitExitCode(string workingDirectory, params string[] arguments)
    {
        return RunGitProcess(workingDirectory, arguments).ExitCode;
    }

    private static (int ExitCode, string StandardOutput, string StandardError) RunGitProcess(
        string workingDirectory,
        params string[] arguments)
    {
        var startInfo = new ProcessStartInfo("git")
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        startInfo.ArgumentList.Add("-c");
        startInfo.ArgumentList.Add("commit.gpgsign=false");
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }
        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Git did not start.");
        var standardOutput = process.StandardOutput.ReadToEndAsync();
        var standardError = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        return (
            process.ExitCode,
            standardOutput.GetAwaiter().GetResult(),
            standardError.GetAwaiter().GetResult());
    }

    private sealed class ResticFixture : IAsyncDisposable
    {
        private ResticFixture(string root, string repository)
        {
            Root = root;
            Repository = repository;
        }

        public string Root { get; }
        public string Repository { get; }

        public static async Task<ResticFixture> CreateAsync(bool initialize = true)
        {
            var root = Path.Combine(Path.GetTempPath(), "Atlasum.Restic.Tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            var repository = Path.Combine(root, "repository");
            var fixture = new ResticFixture(root, repository);
            Directory.CreateDirectory(repository);
            if (initialize)
            {
                await RunResticAsync(
                    ["init", "--repo", repository],
                    Password);
            }

            return fixture;
        }

        public ResticBackupEngine CreateEngine(
            string password = Password,
            string? cacheDirectory = null)
        {
            var executable = Environment.GetEnvironmentVariable("ATLASUM_RESTIC_PATH")
                ?? throw new InvalidOperationException("ATLASUM_RESTIC_PATH is not configured.");
            return new ResticBackupEngine(
                new ResticOptions
                {
                    ExecutablePath = executable,
                    Repositories = new Dictionary<string, string>
                    {
                        ["primary"] = Repository
                    },
                    CacheDirectory = cacheDirectory
                },
                new TestPasswordSource(password));
        }

        public ValueTask DisposeAsync()
        {
            Directory.Delete(Root, recursive: true);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class TestPasswordSource(string password) : IResticPasswordSource
    {
        public ValueTask<string> GetPasswordAsync(string repositoryId, CancellationToken cancellationToken) =>
            ValueTask.FromResult(password);
    }

    private static async Task RunResticAsync(
        IReadOnlyList<string> arguments,
        string password)
    {
        var executable = Environment.GetEnvironmentVariable("ATLASUM_RESTIC_PATH")
            ?? throw new InvalidOperationException("ATLASUM_RESTIC_PATH is not configured.");
        var startInfo = new ProcessStartInfo(executable)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        startInfo.Environment["RESTIC_PASSWORD"] = password;
        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("restic did not start.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(
            process.ExitCode == 0,
            $"restic exited {process.ExitCode}: {await stderr}\n{await stdout}");
    }
}
