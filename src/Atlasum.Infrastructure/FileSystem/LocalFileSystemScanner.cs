using System.IO;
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

                    if (!TryGetAttributes(entry!, out var attributes, out var attributeError))
                    {
                        yield return new ScanFailed(attributeError!);
                        continue;
                    }

                    if ((attributes & FileAttributes.Directory) != 0)
                    {
                        if (excludedDirectories.Contains(Path.GetFullPath(entry!)))
                        {
                            continue;
                        }

                        if (options.MaximumDepth is not int maximumDepth || directoryWorkItem.Depth < maximumDepth)
                        {
                            pendingDirectories.Push(new DirectoryWorkItem(entry!, directoryWorkItem.Depth + 1));
                        }

                        continue;
                    }

                    if (!TryCreateFileRecord(fullRootPath, entry!, attributes, out var file, out var fileError))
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
        out IEnumerator<string> entries,
        out ScanError? error)
    {
        try
        {
            entries = Directory.EnumerateFileSystemEntries(directory, "*", options).GetEnumerator();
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
        IEnumerator<string> entries,
        out string? entry,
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

    private static bool TryGetAttributes(
        string path,
        out FileAttributes attributes,
        out ScanError? error)
    {
        try
        {
            attributes = File.GetAttributes(path);
            error = null;
            return true;
        }
        catch (Exception exception) when (IsFileSystemException(exception))
        {
            attributes = default;
            error = CreateError(path, exception);
            return false;
        }
    }

    private static bool TryCreateFileRecord(
        string rootPath,
        string path,
        FileAttributes attributes,
        out FileRecord? file,
        out ScanError? error)
    {
        try
        {
            var fileInfo = new FileInfo(path);
            file = new FileRecord(
                Path.GetRelativePath(rootPath, path),
                fileInfo.Name,
                fileInfo.Extension,
                fileInfo.Length,
                fileInfo.CreationTimeUtc,
                fileInfo.LastWriteTimeUtc,
                fileInfo.LastAccessTimeUtc,
                attributes);
            error = null;
            return true;
        }
        catch (Exception exception) when (IsFileSystemException(exception))
        {
            file = null;
            error = CreateError(path, exception);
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
}