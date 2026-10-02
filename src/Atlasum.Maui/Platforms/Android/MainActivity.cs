using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;

namespace Atlasum.Maui;

/// <summary>
/// Provides the Android activity hosting the MAUI application.
/// </summary>
[Activity(
    Theme = "@style/Maui.SplashTheme",
    MainLauncher = true,
    ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode |
                           ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
public class MainActivity : MauiAppCompatActivity
{
    /// <inheritdoc />
    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        AndroidFolderPickerBridge.TryComplete(requestCode, resultCode, data);
        base.OnActivityResult(requestCode, resultCode, data);
    }
}