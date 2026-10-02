using Android.Content;
using Android.Net;
using Microsoft.Maui.Storage;
using AndroidUri = Android.Net.Uri;

namespace Atlasum.Maui;

/// <summary>
/// Stores only the Android document-tree identifier needed to revalidate a persisted read grant.
/// </summary>
internal static class AndroidFolderAccessStore
{
    private const string TreeUriKey = "atlasum.scan.android.tree-uri";

    public static bool HasSavedSelection => Preferences.Default.ContainsKey(TreeUriKey);

    public static void Save(AndroidUri treeUri)
    {
        ArgumentNullException.ThrowIfNull(treeUri);
        Preferences.Default.Set(TreeUriKey, treeUri.ToString());
    }

    public static void Clear()
    {
        Preferences.Default.Remove(TreeUriKey);
    }

    public static bool TryGetSavedUri(out AndroidUri? treeUri)
    {
        var value = Preferences.Default.Get(TreeUriKey, string.Empty);
        if (string.IsNullOrWhiteSpace(value))
        {
            treeUri = null;
            return false;
        }

        try
        {
            treeUri = AndroidUri.Parse(value);
            return treeUri is not null;
        }
        catch (Exception)
        {
            Clear();
            treeUri = null;
            return false;
        }
    }

    public static bool HasPersistedReadPermission(ContentResolver resolver, AndroidUri treeUri)
    {
        ArgumentNullException.ThrowIfNull(resolver);
        ArgumentNullException.ThrowIfNull(treeUri);

        return resolver.PersistedUriPermissions?.Any(permission =>
            permission.IsReadPermission
            && string.Equals(permission.Uri?.ToString(), treeUri.ToString(), StringComparison.Ordinal)) == true;
    }
}