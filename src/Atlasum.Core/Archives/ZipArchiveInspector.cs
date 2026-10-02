using System.IO.Compression;

namespace Atlasum.Core.Archives;

/// <summary>
/// Inspects ZIP metadata without extracting files or reading their decompressed contents.
/// </summary>
public sealed class ZipArchiveInspector
{
    /// <summary>
    /// Inspects an open ZIP stream while enforcing entry and declared-size limits.
    /// </summary>
    public ArchiveInspectionResult Inspect(
        Stream archiveStream,
        int maximumEntries = 10_000,
        long maximumTotalUncompressedBytes = 100L * 1024 * 1024 * 1024,
        int maximumReturnedEntries = 200)
    {
        ArgumentNullException.ThrowIfNull(archiveStream);

        if (!archiveStream.CanRead)
        {
            throw new ArgumentException("The archive stream must be readable.", nameof(archiveStream));
        }

        if (maximumEntries <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumEntries));
        }

        if (maximumTotalUncompressedBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumTotalUncompressedBytes));
        }

        if (maximumReturnedEntries <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumReturnedEntries));
        }

        using var archive = new ZipArchive(archiveStream, ZipArchiveMode.Read, leaveOpen: true);
        var entries = new List<ArchiveEntrySummary>();
        var warnings = new List<string>();
        long entryCount = 0;
        long totalCompressedSizeBytes = 0;
        long totalUncompressedSizeBytes = 0;

        foreach (var entry in archive.Entries)
        {
            entryCount++;
            if (entryCount > maximumEntries)
            {
                warnings.Add($"The archive exceeds the configured entry limit of {maximumEntries}.");
                return new ArchiveInspectionResult(
                    ArchiveInspectionStatus.EntryLimitExceeded,
                    entryCount,
                    totalCompressedSizeBytes,
                    totalUncompressedSizeBytes,
                    entries,
                    warnings);
            }

            totalCompressedSizeBytes = CheckedAdd(totalCompressedSizeBytes, entry.CompressedLength);
            totalUncompressedSizeBytes = CheckedAdd(totalUncompressedSizeBytes, entry.Length);
            if (totalUncompressedSizeBytes > maximumTotalUncompressedBytes)
            {
                warnings.Add($"The archive exceeds the configured declared uncompressed-size limit of {maximumTotalUncompressedBytes} bytes.");
                return new ArchiveInspectionResult(
                    ArchiveInspectionStatus.UncompressedSizeLimitExceeded,
                    entryCount,
                    totalCompressedSizeBytes,
                    totalUncompressedSizeBytes,
                    entries,
                    warnings);
            }

            var hasSuspiciousPath = HasSuspiciousPath(entry.FullName);
            var isNestedArchive = IsArchivePath(entry.FullName);

            if (hasSuspiciousPath)
            {
                warnings.Add($"Suspicious archive entry path: {entry.FullName}");
            }

            if (entries.Count < maximumReturnedEntries)
            {
                entries.Add(new ArchiveEntrySummary(
                    entry.FullName,
                    entry.CompressedLength,
                    entry.Length,
                    string.IsNullOrEmpty(entry.Name),
                    hasSuspiciousPath,
                    isNestedArchive));
            }
        }

        if (entryCount > maximumReturnedEntries)
        {
            warnings.Add($"Only the first {maximumReturnedEntries} entry summaries are returned.");
        }

        return new ArchiveInspectionResult(
            ArchiveInspectionStatus.Completed,
            entryCount,
            totalCompressedSizeBytes,
            totalUncompressedSizeBytes,
            entries,
            warnings);
    }

    private static long CheckedAdd(long current, long value)
    {
        try
        {
            return checked(current + value);
        }
        catch (OverflowException exception)
        {
            throw new InvalidDataException("The archive reports sizes that exceed supported limits.", exception);
        }
    }

    private static bool HasSuspiciousPath(string entryPath)
    {
        return entryPath.StartsWith("/", StringComparison.Ordinal)
            || entryPath.StartsWith("\\", StringComparison.Ordinal)
            || entryPath.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries)
                .Any(segment => string.Equals(segment, "..", StringComparison.Ordinal));
    }

    private static bool IsArchivePath(string entryPath)
    {
        var extension = Path.GetExtension(entryPath);
        return extension.Equals(".zip", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".7z", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".rar", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".tar", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".gz", StringComparison.OrdinalIgnoreCase);
    }
}