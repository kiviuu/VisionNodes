using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using VisionNodes.App.Services;
using VisionNodes.App.ViewModels;
using VisionNodes.Core.Nodes.Scripting;

namespace VisionNodes.App.Views;

/// <summary>The "My Python nodes" window; the logic lives in <see cref="PythonNodeManagerViewModel"/>.</summary>
public partial class PythonNodeManagerWindow : Window
{
    public PythonNodeManagerWindow()
    {
        InitializeComponent();
    }

    /// <summary>
    /// The pack dialogs belong to THIS window (it is modal over the main one): the ViewModel gets them now, through
    /// its small interfaces, instead of knowing windows.
    /// </summary>
    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        if (DataContext is PythonNodeManagerViewModel manager)
        {
            manager.Files = new FileDialogService(this);
            manager.ShowImport = import => new PythonNodeImportWindow { DataContext = import }.ShowDialog<bool>(this);
        }
    }

    /// <summary>Exports the nodes selected in the list (the ListBox knows the multi-selection, the ViewModel one item).</summary>
    private async void OnExport(object? sender, RoutedEventArgs e)
    {
        if (DataContext is PythonNodeManagerViewModel manager)
        {
            List<SavedPythonNode> nodes = NodeList.SelectedItems?.OfType<SavedPythonNode>().ToList() ?? [];
            await manager.ExportAsync(nodes);
        }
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
