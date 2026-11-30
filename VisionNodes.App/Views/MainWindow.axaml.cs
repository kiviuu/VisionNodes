using System;
using Avalonia.Controls;
using Avalonia.Input;
using VisionNodes.App.ViewModels;

namespace VisionNodes.App.Views;

public partial class MainWindow : Window
{
    private bool _closeConfirmed;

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

    /// <summary>
    /// Closing with unsaved changes asks "Save changes?" first.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The Closing event must decide synchronously (e.Cancel), but the question is an async dialog.
    /// The usual trick: cancel this close, ask, and if the answer allows it, call Close() again -
    /// with a flag so the second attempt is not asked about again.
    /// </para>
    /// <para>
    /// "async void" is normally a bad idea (nobody can await it, exceptions crash the app), but an
    /// override/event handler that must return void is the one accepted place for it. That is why
    /// everything inside is wrapped in try/catch.
    /// </para>
    /// </remarks>
    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (_closeConfirmed || DataContext is not MainViewModel viewModel || !viewModel.Editor.IsDirty)
        {
            return;
        }

        e.Cancel = true;
        try
        {
            if (await viewModel.ConfirmDiscardChangesAsync())
            {
                _closeConfirmed = true;
                Close();
            }
        }
        catch (Exception ex)
        {
            viewModel.Editor.StatusText = $"Error: {ex.Message}";
        }
    }
}
