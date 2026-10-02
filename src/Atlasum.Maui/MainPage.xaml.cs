namespace Atlasum.Maui;

/// <summary>
/// Hosts the shared Razor application inside a native MAUI page.
/// </summary>
public partial class MainPage : Microsoft.Maui.Controls.ContentPage
{
    /// <summary>
    /// Initializes the native page and its Blazor web view.
    /// </summary>
    public MainPage()
    {
        InitializeComponent();
    }
}