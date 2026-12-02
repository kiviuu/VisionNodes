using Avalonia.Controls;
using Avalonia.Interactivity;

namespace VisionNodes.App.Views;

/// <summary>A yes / no question; closes with true (confirmed) or false.</summary>
public partial class ConfirmDialog : Window
{
    // The XAML previewer and the XAML loader need a parameterless constructor.
    public ConfirmDialog() : this("Confirm", "", "OK")
    {
    }

    public ConfirmDialog(string title, string message, string confirmText)
    {
        InitializeComponent();
        Title = title;
        MessageText.Text = message;
        ConfirmButton.Content = confirmText;
    }

    private void OnConfirm(object? sender, RoutedEventArgs e) => Close(true);

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);
}
