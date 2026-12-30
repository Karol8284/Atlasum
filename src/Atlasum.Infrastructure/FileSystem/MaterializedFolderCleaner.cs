namespace Atlasum.Infrastructure.FileSystem;

public static class MaterializedFolderCleaner
{
    public static void Clean(string rootDirectory, string? directoryNameToKeep = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDirectory);

        var rootPath = Path.GetFullPath(rootDirectory);
        if (!Directory.Exists(rootPath))
        {
            return;
        }

        var directories = Directory.GetDirectories(rootPath);
        var pathComparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        var pathComparer = OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
        string retainedDirectory;
        if (directoryNameToKeep is null)
        {
            if (directories.Length == 0)
            {
                return;
            }

            retainedDirectory = directories
                .OrderByDescending(Directory.GetLastWriteTimeUtc)
                .ThenBy(path => path, pathComparer)
                .First();
        }
        else
        {
            retainedDirectory = Path.GetFullPath(Path.Combine(rootPath, directoryNameToKeep));
            if (!string.Equals(Path.GetDirectoryName(retainedDirectory), rootPath, pathComparison))
            {
                throw new ArgumentException("The retained directory must be a direct child of the root directory.", nameof(directoryNameToKeep));
            }

            if (!Directory.Exists(retainedDirectory))
            {
                throw new DirectoryNotFoundException($"The retained directory '{retainedDirectory}' does not exist.");
            }
        }

        foreach (var directory in directories)
        {
            if (!string.Equals(directory, retainedDirectory, pathComparison))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }
}
