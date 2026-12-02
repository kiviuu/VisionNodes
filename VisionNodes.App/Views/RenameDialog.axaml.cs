using Avalonia.Controls;
using Avalonia.Interactivity;

namespace VisionNodes.App.Views;

/// <summary>Asks for a new name (a group, a group's port); returns the text, or null when cancelled.</summary>
public partial class RenameDialog : Window
{
    // The XAML previewer and the XAML loader need a parameterless constructor.
    public RenameDialog() : this("Rename", "Name", "")
    {
    }

    public RenameDialog(string title, string label, string name)
    {
        InitializeComponent();
        Title = title;
        Label.Text = label;
        NameBox.Text = name;
        // Opened -> focus the box with the old name selected: typing replaces it at once.
        Opened += (_, _) =>
        {
            NameBox.Focus();
            NameBox.SelectAll();
        };
    }

    // An empty name is "cancel": nothing sensible to rename to.
    private void OnOk(object? sender, RoutedEventArgs e) =>
        Close(string.IsNullOrWhiteSpace(NameBox.Text) ? null : NameBox.Text.Trim());

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);
}
