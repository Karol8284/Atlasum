using Android.App;
using Android.Content;
using Android.Net;
using AndroidUri = Android.Net.Uri;

namespace Atlasum.Maui;

/// <summary>
/// Bridges Android's document-tree activity result into an awaitable picker operation.
/// </summary>
internal static class AndroidFolderPickerBridge
{
    private const int RequestCode = 28471;
    private static readonly object SyncRoot = new();
    private static TaskCompletionSource<AndroidFolderPickerSelection>? _pendingSelection;

    public static async Task<AndroidFolderPickerSelection> PickAsync(
        Activity activity,
        CancellationToken cancellationToken)
    {
        var completion = new TaskCompletionSource<AndroidFolderPickerSelection>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        lock (SyncRoot)
        {
            if (_pendingSelection is not null)
            {
                throw new InvalidOperationException("Android folder selection is already in progress.");
            }

            _pendingSelection = completion;
        }

        using var cancellationRegistration = cancellationToken.Register(
            static state => ((TaskCompletionSource<AndroidFolderPickerSelection>)state!).TrySetCanceled(),
            completion);

        try
        {
            activity.RunOnUiThread(() =>
            {
                try
                {
                    var intent = new Intent(Intent.ActionOpenDocumentTree);
                    intent.AddFlags(ActivityFlags.GrantReadUriPermission
                        | ActivityFlags.GrantPersistableUriPermission
                        | ActivityFlags.GrantPrefixUriPermission);
                    activity.StartActivityForResult(intent, RequestCode);
                }
                catch (Exception exception)
                {
                    completion.TrySetException(exception);
                }
            });

            return await completion.Task.ConfigureAwait(false);
        }
        finally
        {
            lock (SyncRoot)
            {
                if (ReferenceEquals(_pendingSelection, completion))
                {
                    _pendingSelection = null;
                }
            }
        }
    }

    public static bool TryComplete(int requestCode, Result resultCode, Intent? data)
    {
        if (requestCode != RequestCode)
        {
            return false;
        }

        TaskCompletionSource<AndroidFolderPickerSelection>? completion;
        lock (SyncRoot)
        {
            completion = _pendingSelection;
        }

        if (completion is null)
        {
            return true;
        }

        if (resultCode == Result.Ok && data?.Data is AndroidUri uri)
        {
            completion.TrySetResult(new AndroidFolderPickerSelection(uri, data.Flags));
        }
        else
        {
            completion.TrySetResult(AndroidFolderPickerSelection.Cancelled);
        }

        return true;
    }
}

internal sealed record AndroidFolderPickerSelection(AndroidUri? Uri, ActivityFlags IntentFlags)
{
    public static AndroidFolderPickerSelection Cancelled { get; } = new(null, (ActivityFlags)0);

    public bool IsSelected => Uri is not null;
}