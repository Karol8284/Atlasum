using System.Security.Cryptography;
using Atlasum.Core.Inventory;

namespace Atlasum.Core.Analysis;

/// <summary>
/// Confirms duplicate candidates with local SHA-256 hashes only after an explicit user request.
/// </summary>
public sealed class DuplicateHashVerifier
{
    /// <summary>
    /// Verifies same-size, same-extension candidates whose individual size does not exceed the configured limit.
    /// </summary>
    public DuplicateVerificationResult Verify(
        string rootPath,
        IEnumerable<FileRecord> files,
        long maximumFileSizeBytes = 512L * 1024 * 1024)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);
        ArgumentNullException.ThrowIfNull(files);

        if (maximumFileSizeBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumFileSizeBytes));
        }

        var fullRootPath = Path.GetFullPath(rootPath);
        var skippedPaths = new List<string>();
        var errors = new List<string>();
        var groups = new List<VerifiedDuplicateGroup>();

        foreach (var candidate in new DuplicateCandidateAnalyzer().Analyze(files))
        {
            if (candidate.SizeBytes > maximumFileSizeBytes)
            {
                skippedPaths.AddRange(candidate.Files.Select(file => file.RelativePath));
                continue;
            }

            var filesByHash = new Dictionary<string, List<FileRecord>>(StringComparer.Ordinal);
            foreach (var file in candidate.Files)
            {
                try
                {
                    var hash = ComputeSha256(ResolveInsideRoot(fullRootPath, file.RelativePath));
                    if (!filesByHash.TryGetValue(hash, out var groupFiles))
                    {
                        groupFiles = [];
                        filesByHash.Add(hash, groupFiles);
                    }

                    groupFiles.Add(file);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    errors.Add($"{file.RelativePath}: {exception.Message}");
                }
            }

            foreach (var (hash, groupFiles) in filesByHash.Where(pair => pair.Value.Count > 1))
            {
                var orderedFiles = groupFiles
                    .OrderBy(file => file.RelativePath, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                groups.Add(new VerifiedDuplicateGroup(
                    hash,
                    candidate.SizeBytes,
                    checked(candidate.SizeBytes * (orderedFiles.Length - 1L)),
                    orderedFiles));
            }
        }

        return new DuplicateVerificationResult(
            groups
                .OrderByDescending(group => group.ReclaimableBytesIfOneCopyIsKept)
                .ThenBy(group => group.Sha256, StringComparer.Ordinal)
                .ToArray(),
            skippedPaths.OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray(),
            errors.OrderBy(error => error, StringComparer.OrdinalIgnoreCase).ToArray());
    }

    private static string ResolveInsideRoot(string rootPath, string relativePath)
    {
        var fullPath = Path.GetFullPath(Path.Combine(rootPath, relativePath));
        var pathFromRoot = Path.GetRelativePath(rootPath, fullPath);

        if (Path.IsPathRooted(pathFromRoot)
            || string.Equals(pathFromRoot, "..", StringComparison.Ordinal)
            || pathFromRoot.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
            || pathFromRoot.StartsWith($"..{Path.AltDirectorySeparatorChar}", StringComparison.Ordinal))
        {
            throw new IOException("The stored relative path escapes the scanned root directory.");
        }

        return fullPath;
    }

    private static string ComputeSha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
}