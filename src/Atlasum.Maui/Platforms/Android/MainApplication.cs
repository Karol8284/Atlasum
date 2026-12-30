using Android.App;
using Android.Runtime;

namespace Atlasum.Maui;

/// <summary>
/// Provides the Android application entry point for the MAUI host.
/// </summary>
[Application(AllowBackup = false, DataExtractionRules = "@xml/data_extraction_rules")]
public class MainApplication(IntPtr handle, JniHandleOwnership ownership)
    : MauiApplication(handle, ownership)
{
    /// <inheritdoc />
    protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
}