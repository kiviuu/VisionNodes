using Avalonia.Controls;
using Avalonia.Interactivity;
using VisionNodes.App.Services;

namespace VisionNodes.App.Views;

/// <summary>"Save changes to X?" with Save / Don't save / Cancel.</summary>
public partial class SaveChangesDialog : Window
{
    // The XAML previewer and the XAML loader need a parameterless constructor.
    public SaveChangesDialog() : this("Untitled")
    {
    }

    public SaveChangesDialog(string documentName)
    {
        InitializeComponent();
        MessageText.Text = $"Do you want to save the changes to \"{documentName}\"?";
    }

    // Close(result) ends ShowDialog<T> and hands the result to the awaiting caller.
    private void OnSave(object? sender, RoutedEventArgs e) => Close(UnsavedChangesChoice.Save);

    private void OnDontSave(object? sender, RoutedEventArgs e) => Close(UnsavedChangesChoice.DontSave);

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(UnsavedChangesChoice.Cancel);
}
