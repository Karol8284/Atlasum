using System.Security.Cryptography;
using Atlasum.Core.Operations;
using Microsoft.VisualBasic.FileIO;
using VisualBasicFileSystem = Microsoft.VisualBasic.FileIO.FileSystem;

namespace Atlasum.Infrastructure.FileSystem;

/// <summary>
/// Performs approved local Windows file operations with copy verification across volumes.
/// </summary>
public sealed class LocalWorkspaceFileSystem : IWorkspaceFileSystem
{
    /// <inheritdoc />
    public PathState GetPathState(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var fullPath = Path.GetFullPath(path);

        try
        {
            var attributes = File.GetAttributes(fullPath);
            var isDirectory = (attributes & FileAttributes.Directory) != 0;

            if (isDirectory)
            {
                var directoryInfo = new DirectoryInfo(fullPath);
                return new PathState(
                    true,
                    true,
                    null,
                    directoryInfo.LastWriteTimeUtc,
                    attributes);
            }

            var fileInfo = new FileInfo(fullPath);
            return new PathState(
                true,
                false,
                fileInfo.Length,
                fileInfo.LastWriteTimeUtc,
                attributes);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return PathState.Missing;
        }
    }

    /// <inheritdoc />
    public void CreateDirectory(string path)
    {
        EnsurePathDoesNotExist(path);
        Directory.CreateDirectory(path);
    }

    /// <inheritdoc />
    public void Move(string sourcePath, string destinationPath)
    {
        var sourceState = GetExistingSourceState(sourcePath);
        EnsurePathDoesNotExist(destinationPath);
        EnsureDestinationParentExists(destinationPath);

        if (IsOnSameVolume(sourcePath, destinationPath))
        {
            if (sourceState.IsDirectory)
            {
                Directory.Move(sourcePath, destinationPath);
            }
            else
            {
                File.Move(sourcePath, destinationPath);
            }

            return;
        }

        Copy(sourcePath, destinationPath);
        VerifyCopiedItem(sourcePath, destinationPath, sourceState.IsDirectory);

        if (sourceState.IsDirectory)
        {
            Directory.Delete(sourcePath, recursive: true);
        }
        else
        {
            File.Delete(sourcePath);
        }
    }

    /// <inheritdoc />
    public void Copy(string sourcePath, string destinationPath)
    {
        var sourceState = GetExistingSourceState(sourcePath);
        EnsurePathDoesNotExist(destinationPath);
        EnsureDestinationParentExists(destinationPath);

        if (sourceState.IsDirectory)
        {
            CopyDirectory(sourcePath, destinationPath);
            return;
        }

        CopyFile(sourcePath, destinationPath);
    }

    /// <inheritdoc />
    public void MoveToRecycleBin(string path)
    {
        EnsureWindows();
        var sourceState = GetExistingSourceState(path);

        if (sourceState.IsDirectory)
        {
            VisualBasicFileSystem.DeleteDirectory(
                path,
                UIOption.OnlyErrorDialogs,
                RecycleOption.SendToRecycleBin,
                UICancelOption.ThrowException);
            return;
        }

        VisualBasicFileSystem.DeleteFile(
            path,
            UIOption.OnlyErrorDialogs,
            RecycleOption.SendToRecycleBin,
            UICancelOption.ThrowException);
    }

    /// <inheritdoc />
    public void DeleteEmptyDirectory(string path)
    {
        var state = GetExistingSourceState(path);
        if (!state.IsDirectory)
        {
            throw new IOException("Only a directory can be deleted as an empty directory.");
        }

        Directory.Delete(path, recursive: false);
    }

    private static PathState GetExistingSourceState(string path)
    {
        var fileSystem = new LocalWorkspaceFileSystem();
        var state = fileSystem.GetPathState(path);

        if (!state.Exists)
        {
            throw new FileNotFoundException("The source path does not exist.", path);
        }

        if (state.IsReparsePoint)
        {
            throw new IOException("Reparse points cannot be modified by workspace operations.");
        }

        return state;
    }

    private void EnsurePathDoesNotExist(string path)
    {
        if (GetPathState(path).Exists)
        {
            throw new IOException($"The destination path already exists: {path}");
        }
    }

    private void EnsureDestinationParentExists(string path)
    {
        var parentPath = Path.GetDirectoryName(Path.GetFullPath(path))
            ?? throw new IOException("The destination path has no parent directory.");
        var parentState = GetPathState(parentPath);

        if (!parentState.Exists || !parentState.IsDirectory)
        {
            throw new DirectoryNotFoundException($"The destination parent directory does not exist: {parentPath}");
        }

        if (parentState.IsReparsePoint)
        {
            throw new IOException("The destination parent directory cannot be a reparse point.");
        }
    }

    private static bool IsOnSameVolume(string sourcePath, string destinationPath)
    {
        var sourceRoot = Path.GetPathRoot(Path.GetFullPath(sourcePath));
        var destinationRoot = Path.GetPathRoot(Path.GetFullPath(destinationPath));
        return string.Equals(sourceRoot, destinationRoot, StringComparison.OrdinalIgnoreCase);
    }

    private static void CopyDirectory(string sourcePath, string destinationPath)
    {
        var sourceState = new LocalWorkspaceFileSystem().GetPathState(sourcePath);
        if (sourceState.IsReparsePoint)
        {
            throw new IOException("A directory reparse point cannot be copied.");
        }

        Directory.CreateDirectory(destinationPath);

        foreach (var directoryPath in Directory.EnumerateDirectories(sourcePath))
        {
            var destinationDirectoryPath = Path.Combine(destinationPath, Path.GetFileName(directoryPath));
            CopyDirectory(directoryPath, destinationDirectoryPath);
        }

        foreach (var filePath in Directory.EnumerateFiles(sourcePath))
        {
            var destinationFilePath = Path.Combine(destinationPath, Path.GetFileName(filePath));
            CopyFile(filePath, destinationFilePath);
        }
    }

    private static void CopyFile(string sourcePath, string destinationPath)
    {
        var sourceState = new LocalWorkspaceFileSystem().GetPathState(sourcePath);
        if (sourceState.IsReparsePoint)
        {
            throw new IOException("A file reparse point cannot be copied.");
        }

        File.Copy(sourcePath, destinationPath, overwrite: false);
        File.SetLastWriteTimeUtc(destinationPath, sourceState.LastWriteTimeUtc!.Value);
        VerifyFilesMatch(sourcePath, destinationPath);
    }

    private static void VerifyCopiedItem(string sourcePath, string destinationPath, bool isDirectory)
    {
        if (isDirectory)
        {
            VerifyDirectoriesMatch(sourcePath, destinationPath);
            return;
        }

        VerifyFilesMatch(sourcePath, destinationPath);
    }

    private static void VerifyDirectoriesMatch(string sourcePath, string destinationPath)
    {
        var sourceDirectories = Directory.EnumerateDirectories(sourcePath, "*", System.IO.SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(sourcePath, path))
            .Append(".")
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var destinationDirectories = Directory.EnumerateDirectories(destinationPath, "*", System.IO.SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(destinationPath, path))
            .Append(".")
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (!sourceDirectories.SequenceEqual(destinationDirectories, StringComparer.OrdinalIgnoreCase))
        {
            throw new IOException("The copied directory structure does not match the source.");
        }

        foreach (var sourceFilePath in Directory.EnumerateFiles(sourcePath, "*", System.IO.SearchOption.AllDirectories))
        {
            var relativePath = Path.GetRelativePath(sourcePath, sourceFilePath);
            var destinationFilePath = Path.Combine(destinationPath, relativePath);
            VerifyFilesMatch(sourceFilePath, destinationFilePath);
        }
    }

    private static void VerifyFilesMatch(string sourcePath, string destinationPath)
    {
        var sourceInfo = new FileInfo(sourcePath);
        var destinationInfo = new FileInfo(destinationPath);

        if (!destinationInfo.Exists || sourceInfo.Length != destinationInfo.Length)
        {
            throw new IOException("The copied file size does not match the source.");
        }

        using var sourceStream = File.OpenRead(sourcePath);
        using var destinationStream = File.OpenRead(destinationPath);
        var sourceHash = SHA256.HashData(sourceStream);
        var destinationHash = SHA256.HashData(destinationStream);

        if (!CryptographicOperations.FixedTimeEquals(sourceHash, destinationHash))
        {
            throw new IOException("The copied file hash does not match the source.");
        }
    }

    private static void EnsureWindows()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Moving an item to the recycle bin is currently supported only on Windows.");
        }
    }
}