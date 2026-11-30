using Avalonia.Controls;
using Avalonia.Input;
using VisionNodes.App.ViewModels;

namespace VisionNodes.App.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
    }

    /// <summary>
    /// Double-click on a palette entry = "Add node". Buttons have a Command property for this, a
    /// ListBox double-click does not, so a small event handler forwards it to the same command.
    /// The first click of the double-click has already selected the item, so CanExecute is true.
    /// </summary>
    private void OnPaletteDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is MainViewModel viewModel && viewModel.AddNodeCommand.CanExecute(null))
        {
            viewModel.AddNodeCommand.Execute(null);
        }
    }
}
