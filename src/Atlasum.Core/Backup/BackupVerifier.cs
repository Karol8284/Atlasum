using System.Security.Cryptography;

namespace Atlasum.Core.Backup;

/// <summary>
/// Compares an existing source directory with an existing backup directory without modifying either one.
/// </summary>
public sealed class BackupVerifier
{
    /// <summary>
    /// Verifies path and size parity, optionally comparing SHA-256 hashes for same-size files.
    /// </summary>
    public BackupVerificationResult Verify(string sourceRootPath, string backupRootPath, bool verifyHashes = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceRootPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(backupRootPath);

        var fullSourceRootPath = Path.GetFullPath(sourceRootPath);
        var fullBackupRootPath = Path.GetFullPath(backupRootPath);

        if (!Directory.Exists(fullSourceRootPath))
        {
            throw new DirectoryNotFoundException($"The source directory was not found: {fullSourceRootPath}");
        }

        if (!Directory.Exists(fullBackupRootPath))
        {
            throw new DirectoryNotFoundException($"The backup directory was not found: {fullBackupRootPath}");
        }

        var missingPaths = new List<string>();
        var mismatchedPaths = new List<string>();
        var errors = new List<string>();
        long sourceFileCount = 0;
        long verifiedFileCount = 0;

        foreach (var sourceFilePath in EnumerateFiles(fullSourceRootPath, errors))
        {
            sourceFileCount++;
            var relativePath = Path.GetRelativePath(fullSourceRootPath, sourceFilePath);
            var backupFilePath = Path.Combine(fullBackupRootPath, relativePath);

            try
            {
                if (!File.Exists(backupFilePath))
                {
                    missingPaths.Add(relativePath);
                    continue;
                }

                var sourceInfo = new FileInfo(sourceFilePath);
                var backupInfo = new FileInfo(backupFilePath);
                if (sourceInfo.Length != backupInfo.Length)
                {
                    mismatchedPaths.Add(relativePath);
                    continue;
                }

                if (verifyHashes && !FilesHaveEqualHash(sourceFilePath, backupFilePath))
                {
                    mismatchedPaths.Add(relativePath);
                    continue;
                }

                verifiedFileCount++;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                errors.Add($"{relativePath}: {exception.Message}");
            }
        }

        return new BackupVerificationResult(
            sourceFileCount,
            verifiedFileCount,
            missingPaths.OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray(),
            mismatchedPaths.OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray(),
            errors.OrderBy(error => error, StringComparer.OrdinalIgnoreCase).ToArray());
    }

    private static IEnumerable<string> EnumerateFiles(string rootPath, ICollection<string> errors)
    {
        var options = new EnumerationOptions
        {
            AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = false,
            RecurseSubdirectories = true,
            ReturnSpecialDirectories = false
        };

        IEnumerator<string>? enumerator = null;
        try
        {
            enumerator = Directory.EnumerateFiles(rootPath, "*", options).GetEnumerator();
            while (true)
            {
                string sourceFilePath;
                try
                {
                    if (!enumerator.MoveNext())
                    {
                        yield break;
                    }

                    sourceFilePath = enumerator.Current;
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    errors.Add($"Enumeration: {exception.Message}");
                    yield break;
                }

                yield return sourceFilePath;
            }
        }
        finally
        {
            enumerator?.Dispose();
        }
    }

    private static bool FilesHaveEqualHash(string sourcePath, string backupPath)
    {
        using var sourceStream = File.OpenRead(sourcePath);
        using var backupStream = File.OpenRead(backupPath);
        var sourceHash = SHA256.HashData(sourceStream);
        var backupHash = SHA256.HashData(backupStream);
        return CryptographicOperations.FixedTimeEquals(sourceHash, backupHash);
    }
}