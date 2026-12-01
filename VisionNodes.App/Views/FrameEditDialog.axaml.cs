using System;
using Avalonia.Controls;
using Avalonia.Interactivity;
using VisionNodes.App.ViewModels.Editor;

namespace VisionNodes.App.Views;

/// <summary>What the frame dialog returns (null = cancelled).</summary>
public sealed record FrameEdit(string Title, string Text, FrameColor Color);

/// <summary>Title, comment and colour of a frame.</summary>
public partial class FrameEditDialog : Window
{
    // The XAML previewer and the XAML loader need a parameterless constructor.
    public FrameEditDialog() : this("Frame", "", FrameColor.Gray)
    {
    }

    public FrameEditDialog(string title, string text, FrameColor color)
    {
        InitializeComponent();
        TitleBox.Text = title;
        CommentBox.Text = text;
        ColorBox.ItemsSource = Enum.GetValues<FrameColor>();
        ColorBox.SelectedItem = color;
        // Opened -> focus the title, with the text selected, so typing replaces it right away.
        Opened += (_, _) =>
        {
            TitleBox.Focus();
            TitleBox.SelectAll();
        };
    }

    private void OnOk(object? sender, RoutedEventArgs e) =>
        Close(new FrameEdit(TitleBox.Text ?? "", CommentBox.Text ?? "", ColorBox.SelectedItem as FrameColor? ?? FrameColor.Gray));

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);
}
