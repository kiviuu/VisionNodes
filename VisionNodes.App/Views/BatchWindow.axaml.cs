using System;
using System.IO;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage; // LaunchDirectoryInfoAsync is an extension method declared here
using VisionNodes.App.ViewModels;

namespace VisionNodes.App.Views;

/// <summary>The batch window (see BatchViewModel). Code-behind only for window-level things.</summary>
public partial class BatchWindow : Window
{
    public BatchWindow()
    {
        InitializeComponent();
    }

    private BatchViewModel? ViewModel => DataContext as BatchViewModel;

    private void OnClose(object? sender, RoutedEventArgs e) => Close();

    /// <summary>
    /// Closing during a run cancels it. The run stops after the images in progress (cancellation is checked
    /// between nodes) and still writes their CSV rows; the window does not wait for that.
    /// </summary>
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (ViewModel is { RunCommand.IsRunning: true } viewModel)
        {
            viewModel.RunCancelCommand.Execute(null);
        }
    }

    /// <summary>
    /// Opens the folder in the system file manager (Explorer / Finder / ...). The Launcher belongs to the
    /// window ("TopLevel"), so this is view code, not ViewModel code. "async void": an event handler.
    /// </summary>
    private async void OnOpenOutputFolder(object? sender, RoutedEventArgs e)
    {
        if (ViewModel?.OutputFolder is not { } folder || !Directory.Exists(folder))
        {
            return; // nothing saved yet - the folder is created by the first run
        }
        try
        {
            await Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(folder));
        }
        catch (Exception)
        {
            // Opening a file manager is a convenience; failing to do so must not crash the app.
        }
    }
}
