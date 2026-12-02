using System;
using System.IO;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using VisionNodes.App.ViewModels;

namespace VisionNodes.App.Views;

/// <summary>The "My templates" window; the logic lives in <see cref="TemplateManagerViewModel"/>.</summary>
public partial class TemplateManagerWindow : Window
{
    public TemplateManagerWindow()
    {
        InitializeComponent();
    }

    /// <summary>A double-click on a template inserts it, like the Insert button.</summary>
    private void OnTemplateDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is TemplateManagerViewModel manager && manager.InsertCommand.CanExecute(null))
        {
            manager.InsertCommand.Execute(null);
        }
    }

    /// <summary>
    /// Shows the template folder in Explorer / Finder - e.g. to back the templates up or copy them to another
    /// computer. Pure view work (it needs the window's Launcher), so it is code-behind, not a command.
    /// </summary>
    private async void OnOpenFolder(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not TemplateManagerViewModel manager)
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
