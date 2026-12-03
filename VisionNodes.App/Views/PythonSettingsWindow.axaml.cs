using Avalonia.Controls;
using Avalonia.Interactivity;

namespace VisionNodes.App.Views;

/// <summary>Tools > Python nodes (see PythonSettingsViewModel).</summary>
public partial class PythonSettingsWindow : Window
{
    public PythonSettingsWindow()
    {
        InitializeComponent();
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}
