using Android.Content;
using Android.Database;
using Android.Net;
using Android.Provider;
using Atlasum.Infrastructure.FileSystem;
using Microsoft.Maui.Storage;
using AndroidUri = Android.Net.Uri;

namespace Atlasum.Maui;

/// <summary>
/// Materializes a selected Android document tree into private local storage for the existing read-only scanner.
/// </summary>
internal static class AndroidFolderTreeMaterializer
{
    private static readonly string[] ChildDocumentColumns =
    [
        DocumentsContract.Document.ColumnDocumentId,
        DocumentsContract.Document.ColumnDisplayName,
        DocumentsContract.Document.ColumnMimeType,
        DocumentsContract.Document.ColumnLastModified
    ];

    public static Task<string> CopyAsync(
        ContentResolver resolver,
        AndroidUri treeUri,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(resolver);
        ArgumentNullException.ThrowIfNull(treeUri);

        return Task.Run(() => CopyTree(resolver, treeUri, cancellationToken), cancellationToken);
    }

    private static string CopyTree(
        ContentResolver resolver,
        AndroidUri treeUri,
        CancellationToken cancellationToken)
    {
        var materializedSourcesDirectory = Path.Combine(FileSystem.AppDataDirectory, "scan-sources");
        var stagingRoot = Path.Combine(materializedSourcesDirectory, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stagingRoot);

        try
        {
            var rootDocumentId = DocumentsContract.GetTreeDocumentId(treeUri)
                ?? throw new InvalidOperationException("Android nie zwrócił identyfikatora wybranego folderu.");
            var visitedDocumentIds = new HashSet<string>(StringComparer.Ordinal);
            CopyDirectory(resolver, treeUri, rootDocumentId, stagingRoot, visitedDocumentIds, cancellationToken);
        }
        catch
        {
            Directory.Delete(stagingRoot, recursive: true);
            throw;
        }

        MaterializedFolderCleaner.Clean(materializedSourcesDirectory, Path.GetFileName(stagingRoot));
        return stagingRoot;
    }

    private static void CopyDirectory(
        ContentResolver resolver,
        AndroidUri treeUri,
        string documentId,
        string destinationDirectory,
        ISet<string> visitedDocumentIds,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!visitedDocumentIds.Add(documentId))
        {
            return;
        }

        var childrenUri = DocumentsContract.BuildChildDocumentsUriUsingTree(treeUri, documentId)
            ?? throw new InvalidOperationException("Android nie udostępnił zawartości wybranego folderu.");
        using var cursor = resolver.Query(childrenUri, ChildDocumentColumns, null, null, null)
            ?? throw new InvalidOperationException("Android nie zwrócił listy elementów wybranego folderu.");

        while (cursor.MoveToNext())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var childDocumentId = GetRequiredString(cursor, DocumentsContract.Document.ColumnDocumentId);
            var displayName = GetOptionalString(cursor, DocumentsContract.Document.ColumnDisplayName);
            var mimeType = GetOptionalString(cursor, DocumentsContract.Document.ColumnMimeType);
            var lastModified = GetOptionalLong(cursor, DocumentsContract.Document.ColumnLastModified);
            var safeName = GetSafeName(displayName, childDocumentId);

            if (string.Equals(mimeType, DocumentsContract.Document.MimeTypeDir, StringComparison.Ordinal))
            {
                var childDirectory = Path.Combine(destinationDirectory, safeName);
                Directory.CreateDirectory(childDirectory);
                CopyDirectory(resolver, treeUri, childDocumentId, childDirectory, visitedDocumentIds, cancellationToken);
                continue;
            }

            var documentUri = DocumentsContract.BuildDocumentUriUsingTree(treeUri, childDocumentId)
                ?? throw new InvalidOperationException("Android nie udostępnił pliku z wybranego folderu.");
            var destinationPath = GetAvailableFilePath(destinationDirectory, safeName);
            CopyFile(resolver, documentUri, destinationPath, lastModified, cancellationToken);
        }
    }

    private static void CopyFile(
        ContentResolver resolver,
        AndroidUri documentUri,
        string destinationPath,
        long? lastModified,
        CancellationToken cancellationToken)
    {
        using var input = resolver.OpenInputStream(documentUri)
            ?? throw new IOException("Android nie otworzył strumienia wybranego pliku.");
        using var output = new FileStream(destinationPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        input.CopyTo(output);

        if (lastModified is > 0)
        {
            File.SetLastWriteTimeUtc(destinationPath, DateTimeOffset.FromUnixTimeMilliseconds(lastModified.Value).UtcDateTime);
        }

        cancellationToken.ThrowIfCancellationRequested();
    }

    private static string GetAvailableFilePath(string directory, string fileName)
    {
        var path = Path.Combine(directory, fileName);
        if (!File.Exists(path))
        {
            return path;
        }

        var name = Path.GetFileNameWithoutExtension(fileName);
        var extension = Path.GetExtension(fileName);
        for (var suffix = 2; ; suffix++)
        {
            path = Path.Combine(directory, $"{name} ({suffix}){extension}");
            if (!File.Exists(path))
            {
                return path;
            }
        }
    }

    private static string GetSafeName(string? displayName, string documentId)
    {
        var candidate = string.IsNullOrWhiteSpace(displayName) ? documentId : displayName;
        candidate = candidate.Replace(Path.DirectorySeparatorChar, '_').Replace(Path.AltDirectorySeparatorChar, '_');
        return string.IsNullOrWhiteSpace(candidate) || candidate is "." or ".." ? documentId : candidate;
    }

    private static string GetRequiredString(ICursor cursor, string columnName)
    {
        var value = GetOptionalString(cursor, columnName);
        return value ?? throw new InvalidOperationException($"Android nie zwrócił wymaganej kolumny {columnName}.");
    }

    private static string? GetOptionalString(ICursor cursor, string columnName)
    {
        var index = cursor.GetColumnIndex(columnName);
        return index < 0 || cursor.IsNull(index) ? null : cursor.GetString(index);
    }

    private static long? GetOptionalLong(ICursor cursor, string columnName)
    {
        var index = cursor.GetColumnIndex(columnName);
        return index < 0 || cursor.IsNull(index) ? null : cursor.GetLong(index);
    }
}