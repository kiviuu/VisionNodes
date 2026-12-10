using System;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Interactivity;
using VisionNodes.App.ViewModels.Editor;

namespace VisionNodes.App.Views;

/// <summary>What the comment dialog returns (null = cancelled).</summary>
public sealed record CommentEdit(CommentKind Kind, string Title, string Text);

/// <summary>Kind, title and text of a comment.</summary>
public partial class CommentEditDialog : Window
{
    // The XAML previewer and the XAML loader need a parameterless constructor.
    public CommentEditDialog() : this(CommentKind.Info, "Comment", "", isNew: true)
    {
    }

    /// <param name="isNew">A comment that is not on the canvas yet: the button says "Add".</param>
    public CommentEditDialog(CommentKind kind, string title, string text, bool isNew)
    {
        InitializeComponent();
        Title = isNew ? "Add comment" : "Edit comment";
        OkButton.Content = isNew ? "Add" : "OK";
        // "Warning - Watch out: it may not work as expected": the kind's name with what it is meant for.
        KindBox.ItemsSource = Enum.GetValues<CommentKind>().Select(k => new KindItem(k)).ToList();
        KindBox.SelectedIndex = (int)kind;
        TitleBox.Text = title;
        BodyBox.Text = text;
        // Opened -> focus the title, with the text selected, so typing replaces it right away.
        Opened += (_, _) =>
        {
            TitleBox.Focus();
            TitleBox.SelectAll();
        };
    }

    private void OnOk(object? sender, RoutedEventArgs e) =>
        Close(new CommentEdit((KindBox.SelectedItem as KindItem)?.Kind ?? CommentKind.Info, TitleBox.Text ?? "", BodyBox.Text ?? ""));

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);

    /// <summary>One entry of the kind list; ToString is what the ComboBox shows.</summary>
    private sealed record KindItem(CommentKind Kind)
    {
        public override string ToString()
        {
            string? purpose = typeof(CommentKind).GetField(Kind.ToString())?.GetCustomAttribute<DescriptionAttribute>()?.Description;
            string name = $"{CommentViewModel.IconOf(Kind)}  {Kind}";
            return purpose is null ? name : $"{name} - {purpose}";
        }
    }
}
