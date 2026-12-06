using System;
using System.ComponentModel;
using System.IO;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using VisionNodes.App.ViewModels;

namespace VisionNodes.App.Views;

/// <summary>The training window. Closing it stops a running training (see TrainingViewModel).</summary>
public partial class TrainingWindow : Window
{
    private TrainingViewModel? _viewModel;

    public TrainingWindow()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (_viewModel is not null)
            {
                _viewModel.PropertyChanged -= OnViewModelChanged;
            }
            _viewModel = DataContext as TrainingViewModel;
            if (_viewModel is not null)
            {
                _viewModel.PropertyChanged += OnViewModelChanged;
            }
        };
    }

    // The newest log line stays in view (like a terminal) - after the text box has taken the new text. The caret
    // goes to the START of the last line, not the end of the text: the box scrolls to the caret in both directions,
    // and the end of a long last line (a path) would scroll every line to its right half.
    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TrainingViewModel.LogText))
        {
            Dispatcher.UIThread.Post(() => Log.CaretIndex = (Log.Text?.LastIndexOf('\n') ?? -1) + 1, DispatcherPriority.Background);
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _viewModel?.Stop();
        base.OnClosed(e);
    }

    private async void OnOpenRunFolder(object? sender, RoutedEventArgs e)
    {
        // The system's file manager (Explorer, Finder...), through the window's launcher.
        if (_viewModel?.RunFolder is { } folder && Directory.Exists(folder))
        {
            await Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(folder));
        }
    }
}
