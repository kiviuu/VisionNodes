using Avalonia.Controls;
using Avalonia.Interactivity;

namespace VisionNodes.App.Views;

/// <summary>The "Import Python nodes" window; true = import the checked nodes. Logic: PythonNodeImportViewModel.</summary>
public partial class PythonNodeImportWindow : Window
{
    public PythonNodeImportWindow()
    {
        InitializeComponent();
    }

    private void OnImport(object? sender, RoutedEventArgs e) => Close(true);

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);
}
