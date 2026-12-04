using System;
using System.IO;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using VisionNodes.App.ViewModels;

namespace VisionNodes.App.Views;

/// <summary>The "My Python nodes" window; the logic lives in <see cref="PythonNodeManagerViewModel"/>.</summary>
public partial class PythonNodeManagerWindow : Window
{
    public PythonNodeManagerWindow()
    {
        InitializeComponent();
    }

    /// <summary>A double-click on a saved node inserts it, like the Insert button.</summary>
    private void OnNodeDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is PythonNodeManagerViewModel manager && manager.InsertCommand.CanExecute(null))
        {
            manager.InsertCommand.Execute(null);
        }
    }

    /// <summary>Shows the folder in Explorer / Finder (to back the nodes up, or copy them to another computer).</summary>
    private async void OnOpenFolder(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not PythonNodeManagerViewModel manager)
        {
            return;
        }
        try
        {
            Directory.CreateDirectory(manager.Folder); // it exists only after the first save
            await Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(manager.Folder));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            manager.Message = $"Cannot open the folder: {ex.Message}";
        }
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}
