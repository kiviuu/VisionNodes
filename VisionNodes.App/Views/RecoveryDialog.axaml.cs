using System;
using System.Globalization;
using System.IO;
using Avalonia.Controls;
using Avalonia.Interactivity;
using VisionNodes.App.Services;

namespace VisionNodes.App.Views;

/// <summary>"Recover the unsaved changes?" with Recover / Discard / Later.</summary>
public partial class RecoveryDialog : Window
{
    // The XAML previewer and the XAML loader need a parameterless constructor.
    public RecoveryDialog() : this(null, DateTime.UtcNow)
    {
    }

    public RecoveryDialog(string? projectPath, DateTime savedAt)
    {
        InitializeComponent();
        // Year-month-day: the same on every system, no "is 04/12 April or December?" doubt.
        string time = savedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        string project = projectPath is null
            ? "a project that was never saved"
            : $"\"{Path.GetFileNameWithoutExtension(projectPath)}\" ({projectPath})";
        MessageText.Text =
            $"VisionNodes did not close normally last time. Unsaved changes to {project} were backed up at {time}.\n\n" +
            "Recover them? They open as unsaved changes - save the project to keep them.";
    }

    private void OnRecover(object? sender, RoutedEventArgs e) => Close(RecoveryChoice.Recover);

    private void OnDiscard(object? sender, RoutedEventArgs e) => Close(RecoveryChoice.Discard);

    private void OnLater(object? sender, RoutedEventArgs e) => Close(RecoveryChoice.Later);
}
