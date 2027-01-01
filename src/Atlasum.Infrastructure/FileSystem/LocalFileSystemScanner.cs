using System.IO;
using System.IO.Enumeration;
using System.Security;
using Atlasum.Core.Inventory;

namespace Atlasum.Infrastructure.FileSystem;

public sealed class LocalFileSystemScanner : IFileScanner
{
    public IEnumerable<ScanEvent> Scan(
        string rootPath,
        ScanOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);

        var fullRootPath = Path.GetFullPath(rootPath);

        if (!Directory.Exists(fullRootPath))
        {
            throw new DirectoryNotFoundException($"Root directory was not found: {fullRootPath}");
        }

        options ??= new ScanOptions();

        if (options.MaximumDepth is < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "The maximum scan depth cannot be negative.");
        }

        var enumerationOptions = new EnumerationOptions
        {
            AttributesToSkip = GetAttributesToSkip(options),
            IgnoreInaccessible = false,
            RecurseSubdirectories = false,
            ReturnSpecialDirectories = false
        };
        var excludedDirectories = NormalizeExcludedDirectories(fullRootPath, options.ExcludedDirectoryPaths);

        var pendingDirectories = new Stack<DirectoryWorkItem>();
        pendingDirectories.Push(new DirectoryWorkItem(fullRootPath, 0));

        while (pendingDirectories.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var directoryWorkItem = pendingDirectories.Pop();
            var directory = directoryWorkItem.Path;

            if (!TryOpenEntries(directory, enumerationOptions, out var entries, out var directoryError))
            {
                yield return new ScanFailed(directoryError!);
                continue;
            }

            using (entries!)
            {
                while (true)
                {
                    var enumerationStatus = TryMoveNext(entries, out var entry, out var enumerationError);

                    if (enumerationStatus == DirectoryEnumerationStatus.Completed)
                    {
                        break;
                    }

                    if (enumerationStatus == DirectoryEnumerationStatus.Failed)
                    {
                        yield return new ScanFailed(enumerationError!);
                        break;
                    }

                    cancellationToken.ThrowIfCancellationRequested();

                    if (entry!.Error is not null)
                    {
                        yield return new ScanFailed(entry.Error);
                        continue;
                    }

                    if (entry!.IsDirectory)
                    {
                        if (excludedDirectories.Contains(entry.FullPath))
                        {
                            continue;
                        }

                        if (options.MaximumDepth is not int maximumDepth || directoryWorkItem.Depth < maximumDepth)
                        {
                            pendingDirectories.Push(
                                new DirectoryWorkItem(
                                    entry.FullPath,
                                    directoryWorkItem.Depth + 1));
                        }

                        continue;
                    }

                    if (!TryCreateFileRecord(
                            fullRootPath,
                            entry,
                            out var file,
                            out var fileError))
                    {
                        yield return new ScanFailed(fileError!);
                        continue;
                    }

                    yield return new FileDiscovered(file!);
                }
            }
        }
    }

    private static FileAttributes GetAttributesToSkip(ScanOptions options)
    {
        var attributesToSkip = options.IncludeHiddenAndSystemFiles
            ? FileAttributes.None
            : FileAttributes.Hidden | FileAttributes.System;

        if (!options.FollowReparsePoints)
        {
            attributesToSkip |= FileAttributes.ReparsePoint;
        }

        return attributesToSkip;
    }

    private static HashSet<string> NormalizeExcludedDirectories(
        string rootPath,
        IReadOnlyList<string> excludedDirectoryPaths)
    {
        ArgumentNullException.ThrowIfNull(excludedDirectoryPaths);

        return excludedDirectoryPaths
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => Path.IsPathFullyQualified(path)
                ? Path.GetFullPath(path)
                : Path.GetFullPath(Path.Combine(rootPath, path)))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private static bool TryOpenEntries(
        string directory,
        EnumerationOptions options,
        out IEnumerator<LocalFileSystemEntry> entries,
        out ScanError? error)
    {
        try
        {
            entries = new FileSystemEnumerable<LocalFileSystemEntry>(
                directory,
                (ref FileSystemEntry entry) => CreateEntry(directory, ref entry),
                options).GetEnumerator();
            error = null;
            return true;
        }
        catch (Exception exception) when (IsFileSystemException(exception))
        {
            entries = null!;
            error = CreateError(directory, exception);
            return false;
        }
    }

    private static DirectoryEnumerationStatus TryMoveNext(
        IEnumerator<LocalFileSystemEntry> entries,
        out LocalFileSystemEntry? entry,
        out ScanError? error)
    {
        try
        {
            if (!entries.MoveNext())
            {
                entry = null;
                error = null;
                return DirectoryEnumerationStatus.Completed;
            }

            entry = entries.Current;
            error = null;
            return DirectoryEnumerationStatus.Entry;
        }
        catch (Exception exception) when (IsFileSystemException(exception))
        {
            entry = null;
            error = CreateError("directory enumeration", exception);
            return DirectoryEnumerationStatus.Failed;
        }
    }

    private static LocalFileSystemEntry CreateEntry(
        string directory,
        ref FileSystemEntry entry)
    {
        try
        {
            return new LocalFileSystemEntry(
                entry.ToFullPath(),
                entry.IsDirectory,
                entry.Attributes,
                entry.Length,
                entry.CreationTimeUtc,
                entry.LastWriteTimeUtc,
                entry.LastAccessTimeUtc,
                null);
        }
        catch (Exception exception) when (IsFileSystemException(exception))
        {
            var path = directory;
            try
            {
                path = Path.Combine(directory, entry.FileName.ToString());
            }
            catch (Exception pathException) when (IsFileSystemException(pathException))
            {
                // The containing directory is still useful diagnostic context.
            }

            return new LocalFileSystemEntry(
                path,
                false,
                default,
                0,
                default,
                default,
                default,
                CreateError(path, exception));
        }
    }

    private static bool TryCreateFileRecord(
        string rootPath,
        LocalFileSystemEntry entry,
        out FileRecord? file,
        out ScanError? error)
    {
        try
        {
            file = new FileRecord(
                Path.GetRelativePath(rootPath, entry.FullPath),
                Path.GetFileName(entry.FullPath),
                Path.GetExtension(entry.FullPath),
                entry.Length,
                entry.CreationTimeUtc.UtcDateTime,
                entry.LastWriteTimeUtc.UtcDateTime,
                entry.LastAccessTimeUtc.UtcDateTime,
                entry.Attributes);
            error = null;
            return true;
        }
        catch (Exception exception) when (IsFileSystemException(exception))
        {
            file = null;
            error = CreateError(entry.FullPath, exception);
            return false;
        }
    }

    private static bool IsFileSystemException(Exception exception)
    {
        return exception is IOException or UnauthorizedAccessException or SecurityException;
    }

    private static ScanError CreateError(string path, Exception exception)
    {
        return new ScanError(path, exception.GetType().Name, exception.Message);
    }

    private enum DirectoryEnumerationStatus
    {
        Entry,
        Completed,
        Failed
    }

    private sealed record DirectoryWorkItem(string Path, int Depth);

    private sealed record LocalFileSystemEntry(
        string FullPath,
        bool IsDirectory,
        FileAttributes Attributes,
        long Length,
        DateTimeOffset CreationTimeUtc,
        DateTimeOffset LastWriteTimeUtc,
        DateTimeOffset LastAccessTimeUtc,
        ScanError? Error);
}