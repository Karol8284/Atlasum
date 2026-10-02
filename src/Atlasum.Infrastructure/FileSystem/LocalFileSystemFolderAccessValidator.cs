using Atlasum.Core.Inventory;

namespace Atlasum.Infrastructure.FileSystem;

/// <summary>
/// Validates folder access using the local operating system file system.
/// </summary>
public sealed class LocalFileSystemFolderAccessValidator : IScanFolderAccessValidator
{
    /// <inheritdoc />
    public ScanFolderAccessResult Validate(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return new(
                ScanFolderAccessStatus.InvalidPath,
                null,
                "Podaj ścieżkę folderu do przeskanowania.");
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(Environment.ExpandEnvironmentVariables(path.Trim()));
        }
        catch (ArgumentException)
        {
            return new(
                ScanFolderAccessStatus.InvalidPath,
                null,
                "Ścieżka folderu jest nieprawidłowa.");
        }

        if (File.Exists(fullPath))
        {
            return new(
                ScanFolderAccessStatus.NotDirectory,
                fullPath,
                "Wybrana ścieżka wskazuje plik, a nie folder.");
        }

        if (!Directory.Exists(fullPath))
        {
            return new(
                ScanFolderAccessStatus.NotFound,
                fullPath,
                "Folder nie istnieje albo nie jest dostępny.");
        }

        try
        {
            using var entries = Directory.EnumerateFileSystemEntries(fullPath).GetEnumerator();
            _ = entries.MoveNext();

            return new(ScanFolderAccessStatus.Available, fullPath, null);
        }
        catch (UnauthorizedAccessException)
        {
            return new(
                ScanFolderAccessStatus.AccessDenied,
                fullPath,
                "Brak uprawnień do odczytu wybranego folderu.");
        }
        catch (IOException)
        {
            return new(
                ScanFolderAccessStatus.AccessDenied,
                fullPath,
                "Wybrany folder jest chwilowo niedostępny.");
        }
    }
}