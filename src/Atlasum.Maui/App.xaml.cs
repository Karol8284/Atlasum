namespace Atlasum.Maui;

/// <summary>
/// Represents the native application lifecycle entry point.
/// </summary>
public partial class App : Microsoft.Maui.Controls.Application
{
    /// <summary>
    /// Initializes the native shell containing the shared Blazor interface.
    /// </summary>
    public App()
    {
        InitializeComponent();
    }

    /// <inheritdoc />
    protected override Microsoft.Maui.Controls.Window CreateWindow(Microsoft.Maui.IActivationState? activationState)
    {
        return new Microsoft.Maui.Controls.Window(new MainPage());
    }
}