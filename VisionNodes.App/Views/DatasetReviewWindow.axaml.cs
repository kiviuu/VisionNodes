using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using VisionNodes.App.ViewModels;

namespace VisionNodes.App.Views;

/// <summary>
/// The review window of a Dataset node's annotations (see DatasetReviewWindow.axaml). The code-behind only starts the
/// review, turns keys into the ViewModel's commands and tells it when the window closes.
/// </summary>
public partial class DatasetReviewWindow : Window
{
    public DatasetReviewWindow() => InitializeComponent();

    private DatasetReviewViewModel? Review => DataContext as DatasetReviewViewModel;

    protected override async void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        Canvas.Focus();
        if (Review is { } review)
        {
            await review.StartAsync();
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        Review?.Close(); // the image on screen was seen too
        base.OnClosed(e);
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();

    /// <summary>
    /// The keys of the review. Tunnel (preview) phase would steal arrows from the Go-to box, so this is the bubble
    /// phase - and nothing happens while a text box has the focus (typing a number must stay typing).
    /// </summary>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || Review is not { } review || FocusManager?.GetFocusedElement() is TextBox)
        {
            return;
        }
        switch (e.Key)
        {
            case Key.Right:
                review.NextCommand.Execute(null);
                break;
            case Key.Left:
                review.PreviousCommand.Execute(null);
                break;
            case Key.Delete or Key.Back:
                review.ToggleSelectedRemovedCommand.Execute(null);
                break;
            case Key.E:
                review.ToggleExcludedCommand.Execute(null);
                break;
            case Key.Escape:
                review.Select(null);
                break;
            case >= Key.D1 and <= Key.D9 or >= Key.NumPad1 and <= Key.NumPad9:
                int index = e.Key >= Key.NumPad1 ? e.Key - Key.NumPad1 : e.Key - Key.D1;
                if (index < review.Classes.Count)
                {
                    review.PickClass(review.Classes[index]);
                }
                break;
            default:
                return;
        }
        e.Handled = true;
    }
}
