using Avalonia.Controls;

namespace VisionNodes.App.Views;

/// <summary>The splash screen shown while the main window is created (see App.OnFrameworkInitializationCompleted).</summary>
public partial class SplashWindow : Window
{
    public SplashWindow()
    {
        InitializeComponent();
        // Composed texts are set here: x:Static in XAML can show a constant, not "Created by " + a constant.
        AuthorText.Text = $"Created by {AppInfo.Author}";
        VersionText.Text = $"Version {AppInfo.Version} (in development)";
        CopyrightText.Text = AppInfo.Copyright;
    }
}
