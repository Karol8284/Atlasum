using Atlasum.Application.Scanning;

#if WINDOWS
using Windows.Storage.Pickers;
using WinRT.Interop;
#endif
#if ANDROID
using Android.App;
using Android.Content;
using Microsoft.Maui.ApplicationModel;
#endif

namespace Atlasum.Maui;

/// <summary>
/// Provides a native folder picker where the selected result is a local filesystem path.
/// </summary>
public sealed class MauiScanFolderPicker : IScanFolderPicker
{
    /// <inheritdoc />
    public bool IsAvailable
    {
        get
        {
#if WINDOWS
            return true;
#elif ANDROID
            return true;
#else
            return false;
#endif
        }
    }

    /// <inheritdoc />
    public bool CanReuseLastSelection
    {
        get
        {
#if ANDROID
            return AndroidFolderAccessStore.HasSavedSelection;
#else
            return false;
#endif
        }
    }

    /// <inheritdoc />
    public async Task<ScanFolderPickerResult> PickAsync(CancellationToken cancellationToken = default)
    {
#if WINDOWS
        var windows = Microsoft.Maui.Controls.Application.Current?.Windows;
        var mauiWindow = windows is { Count: > 0 } ? windows[0] : null;
        if (mauiWindow?.Handler?.PlatformView is not Microsoft.UI.Xaml.Window nativeWindow)
        {
            return new(
                ScanFolderPickerStatus.Failed,
                null,
                "Nie można uzyskać dostępu do okna wyboru folderu Windows.");
        }

        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(nativeWindow));

        var folder = await picker.PickSingleFolderAsync().AsTask(cancellationToken);
        return folder is null
            ? new(ScanFolderPickerStatus.Cancelled, null, null)
            : new(ScanFolderPickerStatus.Selected, folder.Path, null);
#elif ANDROID
        var activity = Platform.CurrentActivity;
        if (activity is null)
        {
            return new(
                ScanFolderPickerStatus.Failed,
                null,
                "Nie można uzyskać dostępu do aktywności Androida potrzebnej do wyboru folderu.");
        }

        try
        {
            var selection = await AndroidFolderPickerBridge.PickAsync(activity, cancellationToken);
            if (!selection.IsSelected)
            {
                return new(ScanFolderPickerStatus.Cancelled, null, null);
            }

            var contentResolver = activity.ContentResolver;
            if (contentResolver is null)
            {
                return new(ScanFolderPickerStatus.Failed, null, "Android nie udostępnił resolvera wybranego folderu.");
            }

            var persistableFlags = selection.IntentFlags
                & (ActivityFlags.GrantReadUriPermission | ActivityFlags.GrantWriteUriPermission);
            if (persistableFlags != (ActivityFlags)0)
            {
                try
                {
                    contentResolver.TakePersistableUriPermission(selection.Uri!, persistableFlags);
                }
                catch (Java.Lang.SecurityException)
                {
                    // Some providers allow the current selection but do not support persisted grants.
                }
            }

            if (AndroidFolderAccessStore.HasPersistedReadPermission(contentResolver, selection.Uri!))
            {
                AndroidFolderAccessStore.Save(selection.Uri!);
            }
            else
            {
                AndroidFolderAccessStore.Clear();
            }

            var localSnapshotPath = await AndroidFolderTreeMaterializer.CopyAsync(
                contentResolver,
                selection.Uri!,
                cancellationToken);
            return new(ScanFolderPickerStatus.Selected, localSnapshotPath, null);
        }
        catch (OperationCanceledException)
        {
            return new(ScanFolderPickerStatus.Cancelled, null, null);
        }
        catch (Exception exception) when (exception is IOException or Java.Lang.SecurityException or InvalidOperationException)
        {
            return new(ScanFolderPickerStatus.Failed, null, $"Nie można odczytać wybranego folderu Androida: {exception.Message}");
        }
#else
        await Task.CompletedTask;
        return new(
            ScanFolderPickerStatus.Unsupported,
            null,
            "Ten host nie udostępnia jeszcze folderu jako zwykłej ścieżki systemowej.");
#endif
    }

    /// <inheritdoc />
    public async Task<ScanFolderPickerResult> ReuseLastAsync(CancellationToken cancellationToken = default)
    {
#if ANDROID
        var activity = Platform.CurrentActivity;
        if (activity is null)
        {
            return new(
                ScanFolderPickerStatus.Failed,
                null,
                "Nie można uzyskać dostępu do aktywności Androida potrzebnej do ponownego użycia folderu.");
        }

        var contentResolver = activity.ContentResolver;
        if (contentResolver is null || !AndroidFolderAccessStore.TryGetSavedUri(out var treeUri) || treeUri is null)
        {
            AndroidFolderAccessStore.Clear();
            return new(
                ScanFolderPickerStatus.Expired,
                null,
                "Poprzedni dostęp do folderu Androida wygasł. Wybierz folder ponownie.");
        }

        if (!AndroidFolderAccessStore.HasPersistedReadPermission(contentResolver, treeUri))
        {
            AndroidFolderAccessStore.Clear();
            return new(
                ScanFolderPickerStatus.Expired,
                null,
                "Poprzedni dostęp do folderu Androida wygasł. Wybierz folder ponownie.");
        }

        try
        {
            var localSnapshotPath = await AndroidFolderTreeMaterializer.CopyAsync(contentResolver, treeUri, cancellationToken);
            return new(ScanFolderPickerStatus.Selected, localSnapshotPath, null);
        }
        catch (OperationCanceledException)
        {
            return new(ScanFolderPickerStatus.Cancelled, null, null);
        }
        catch (Exception exception) when (exception is IOException or Java.Lang.SecurityException or InvalidOperationException)
        {
            AndroidFolderAccessStore.Clear();
            return new(
                ScanFolderPickerStatus.Expired,
                null,
                $"Poprzedni dostęp do folderu Androida wygasł lub stał się niedostępny: {exception.Message}");
        }
#else
        await Task.CompletedTask;
        return new(
            ScanFolderPickerStatus.Unsupported,
            null,
            "Ponowne użycie folderu jest dostępne tylko dla Androidowego Storage Access Framework.");
#endif
    }
}