using System;
using Avalonia.Controls;
using Avalonia.Interactivity;
using VisionNodes.App.ViewModels;

namespace VisionNodes.App.Views;

/// <summary>About VisionNodes: version, author, license and third-party notices (Help > About VisionNodes).</summary>
public partial class AboutWindow : Window
{
    public AboutWindow()
    {
        InitializeComponent();
        DataContext = new AboutViewModel();
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();

    /// <summary>"async void": an event handler, the accepted exception - so the failure is caught here.</summary>
    private async void OnOpenWebsite(object? sender, RoutedEventArgs e)
    {
        try
        {
            // Launcher belongs to the window (TopLevel): it asks the system to open the default browser.
            await Launcher.LaunchUriAsync(new Uri(AppInfo.Website));
        }
        catch (Exception)
        {
            // No browser available (e.g. a minimal Linux): the address is visible on the button anyway.
        }
    }
}
