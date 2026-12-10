using Avalonia.Controls;
using Avalonia.Interactivity;
using VisionNodes.App.ViewModels;

namespace VisionNodes.App.Views;

/// <summary>Tools > Settings (see SettingsViewModel).</summary>
public partial class SettingsWindow : Window
{
    public SettingsWindow()
    {
        InitializeComponent();
    }

    /// <summary>Closes only when the settings were also stored; otherwise the window stays and says why (they apply anyway).</summary>
    private void OnSave(object? sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel viewModel && viewModel.Save())
        {
            Close();
        }
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close();
}
