using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using Atlasum.Application.Backup;

namespace Atlasum.Infrastructure.Restic;

public sealed class ResticBackupVerificationService : IResticBackupVerificationService
{
    private static StringComparer PathComparer =>
        OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;

    private readonly IBackupEngine _engine;
    private readonly string _verificationRoot;

    public ResticBackupVerificationService(
        IBackupEngine engine,
        string? verificationRoot = null)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _verificationRoot = Path.GetFullPath(
            verificationRoot ??
            Path.Combine(Path.GetTempPath(), "Atlasum.BackupVerification"));
    }

    public async Task<BackupVerificationResult> VerifyLatestAsync(
        string repositoryId,
        string sourcePath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryId);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        var snapshots = await _engine.ListSnapshotsAsync(
            repositoryId,
            cancellationToken);
        var sourceFullPath = Path.GetFullPath(sourcePath);
        var latest = snapshots
            .Where(snapshot => snapshot.Paths.Any(path =>
                string.Equals(
                    Path.GetFullPath(path),
                    sourceFullPath,
                    OperatingSystem.IsWindows()
                        ? StringComparison.OrdinalIgnoreCase
                        : StringComparison.Ordinal)))
            .OrderByDescending(snapshot => snapshot.CreatedAtUtc)
            .FirstOrDefault();
        if (latest is null)
        {
            return new BackupVerificationResult(
                false,
                null,
                0,
                0,
                ["No snapshot for the configured source exists."]);
        }

        Directory.CreateDirectory(_verificationRoot);
        var restoreRoot = Path.Combine(
            _verificationRoot,
            Guid.NewGuid().ToString("N"));
        try
        {
            var restore = await _engine.RestoreAsync(
                new RestoreRequest(
                    repositoryId,
                    latest.Id,
                    sourceFullPath,
                    restoreRoot),
                cancellationToken);
            if (restore.State != BackupOperationState.Complete)
            {
                return new BackupVerificationResult(
                    false,
                    latest.Id,
                    0,
                    0,
                    restore.Problems.Count > 0
                        ? restore.Problems
                        : [$"Restore failed: {restore.FailureReason}."]);
            }

            var errors = new List<string>();
            var sourceFiles = EnumerateRelativeFiles(
                sourceFullPath,
                "Source",
                errors,
                cancellationToken);
            var restoredFiles = EnumerateRelativeFiles(
                restoreRoot,
                "Restore",
                errors,
                cancellationToken);
            var sourceDirectories = EnumerateRelativeDirectories(
                sourceFullPath,
                "Source",
                errors,
                cancellationToken);
            var restoredDirectories = EnumerateRelativeDirectories(
                restoreRoot,
                "Restore",
                errors,
                cancellationToken);

            foreach (var relativePath in sourceFiles.Keys.Except(
                         restoredFiles.Keys,
                         PathComparer))
            {
                errors.Add($"Source file absent in restore: {relativePath}");
            }

            foreach (var relativePath in restoredFiles.Keys.Except(
                         sourceFiles.Keys,
                         PathComparer))
            {
                errors.Add($"Unexpected file in restore: {relativePath}");
            }

            foreach (var relativePath in sourceDirectories.Except(
                         restoredDirectories,
                         PathComparer))
            {
                errors.Add($"Missing directory in restore: {relativePath}");
            }

            foreach (var relativePath in restoredDirectories.Except(
                         sourceDirectories,
                         PathComparer))
            {
                errors.Add($"Unexpected directory in restore: {relativePath}");
            }

            var fileCount = 0;
            long byteCount = 0;
            foreach (var relativePath in sourceFiles.Keys.Intersect(
                         restoredFiles.Keys,
                         PathComparer))
            {
                var sourceFile = sourceFiles[relativePath];
                var restoredFile = restoredFiles[relativePath];
                var restoredHash = await HashFileAsync(
                    restoredFile,
                    cancellationToken);
                var sourceHash = await HashFileAsync(
                    sourceFile,
                    cancellationToken);
                if (!CryptographicOperations.FixedTimeEquals(
                        restoredHash,
                        sourceHash))
                {
                    errors.Add($"SHA-256 mismatch: {relativePath}");
                    continue;
                }

                fileCount++;
                byteCount = checked(
                    byteCount + new FileInfo(restoredFile).Length);
            }

            var gitDirectory = Path.Combine(restoreRoot, ".git");
            if (Directory.Exists(gitDirectory))
            {
                var gitError = await VerifyGitAsync(
                    restoreRoot,
                    cancellationToken);
                if (gitError is not null)
                {
                    errors.Add(gitError);
                }
            }

            return new BackupVerificationResult(
                errors.Count == 0,
                latest.Id,
                fileCount,
                byteCount,
                errors);
        }
        finally
        {
            ClearReadOnlyAndDelete(restoreRoot);
        }
    }

    private static async Task<byte[]> HashFileAsync(
        string path,
        CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            128 * 1024,
            FileOptions.SequentialScan | FileOptions.Asynchronous);
        return await SHA256.HashDataAsync(stream, cancellationToken);
    }

    private static Dictionary<string, string> EnumerateRelativeFiles(
        string rootPath,
        string sideName,
        ICollection<string> errors,
        CancellationToken cancellationToken)
    {
        var result = new Dictionary<string, string>(PathComparer);
        var options = new EnumerationOptions
        {
            AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = false,
            RecurseSubdirectories = true,
            ReturnSpecialDirectories = false
        };

        try
        {
            foreach (var path in Directory.EnumerateFiles(rootPath, "*", options))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var relativePath = Path.GetRelativePath(rootPath, path);
                result[relativePath] = path;
            }
        }
        catch (Exception exception) when (
            exception is IOException
            or UnauthorizedAccessException
            or System.Security.SecurityException)
        {
            errors.Add($"{sideName} file enumeration failed: {exception.Message}");
        }

        return result;
    }

    private static IReadOnlyList<string> EnumerateRelativeDirectories(
        string rootPath,
        string sideName,
        ICollection<string> errors,
        CancellationToken cancellationToken)
    {
        var result = new List<string>();
        var options = new EnumerationOptions
        {
            AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = false,
            RecurseSubdirectories = true,
            ReturnSpecialDirectories = false
        };

        try
        {
            foreach (var path in Directory.EnumerateDirectories(rootPath, "*", options))
            {
                cancellationToken.ThrowIfCancellationRequested();
                result.Add(Path.GetRelativePath(rootPath, path));
            }
        }
        catch (Exception exception) when (
            exception is IOException
            or UnauthorizedAccessException
            or System.Security.SecurityException)
        {
            errors.Add($"{sideName} directory enumeration failed: {exception.Message}");
        }

        return result;
    }

    private static async Task<string?> VerifyGitAsync(
        string workingDirectory,
        CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo("git")
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        startInfo.ArgumentList.Add("fsck");
        startInfo.ArgumentList.Add("--full");
        Process? process = null;
        try
        {
            process = Process.Start(startInfo);
            if (process is null)
            {
                return "git fsck could not be started.";
            }

            var error = process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);
            return process.ExitCode == 0
                ? null
                : $"git fsck failed: {await error}";
        }
        catch (Exception exception) when (
            exception is Win32Exception
            or FileNotFoundException
            or DirectoryNotFoundException)
        {
            return $"git fsck is unavailable: {exception.Message}";
        }
        finally
        {
            process?.Dispose();
        }
    }

    private static void ClearReadOnlyAndDelete(string path)
    {
        if (!Directory.Exists(path))
        {
            return;
        }

        foreach (var file in Directory.EnumerateFiles(
                     path,
                     "*",
                     SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        Directory.Delete(path, recursive: true);
    }
}
