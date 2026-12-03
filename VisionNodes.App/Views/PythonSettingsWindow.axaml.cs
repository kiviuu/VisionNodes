using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using VisionNodes.App.ViewModels;

namespace VisionNodes.App.Views;

/// <summary>Tools > Python nodes (see PythonSettingsViewModel).</summary>
public partial class PythonSettingsWindow : Window
{
    public PythonSettingsWindow()
    {
        InitializeComponent();
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();

    /// <summary>A double-click on a found interpreter: use it (the same as selecting it and pressing the button).</summary>
    private void OnCandidateDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is PythonSettingsViewModel viewModel && viewModel.UseSelectedCommand.CanExecute(null))
        {
            viewModel.UseSelectedCommand.Execute(null);
        }
    }
}
