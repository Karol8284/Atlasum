namespace Atlasum.Maui.WinUI;

/// <summary>
/// Provides the Windows application entry point for the MAUI host.
/// </summary>
public partial class App : MauiWinUIApplication
{
    /// <inheritdoc />
    protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
}