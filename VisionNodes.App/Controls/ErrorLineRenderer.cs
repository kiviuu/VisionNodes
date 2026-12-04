using Avalonia;
using Avalonia.Media;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;

namespace VisionNodes.App.Controls;

/// <summary>
/// Marks the line a Python error points at: a red background across the whole line, and a stronger red bar at its left
/// edge - so after Ctrl+Enter the failing line is visible at once, not only through "Go to line".
/// </summary>
/// <remarks>
/// An AvaloniaEdit background renderer: it draws BEHIND the text (KnownLayer.Background), so the text and its colours
/// stay readable, and in both themes (a translucent red works on light and dark). Only visible lines are drawn: the
/// view asks for them while scrolling, a hidden line costs nothing.
/// </remarks>
public sealed class ErrorLineRenderer : IBackgroundRenderer
{
    private static readonly IBrush LineBrush = new SolidColorBrush(Color.FromArgb(0x38, 0xF8, 0x51, 0x49));
    private static readonly IBrush BarBrush = new SolidColorBrush(Color.FromRgb(0xF8, 0x51, 0x49));

    /// <summary>
    /// The line to mark, or null for none. A DocumentLine, not a number: AvaloniaEdit moves it with the text, so lines
    /// typed or deleted above it do not leave the mark on the wrong line; deleting the line itself removes the mark.
    /// After a change, redraw: TextView.InvalidateLayer(Layer).
    /// </summary>
    public DocumentLine? Line { get; set; }

    public KnownLayer Layer => KnownLayer.Background;

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        if (Line is not { IsDeleted: false } line || textView.Document is null)
        {
            return;
        }
        // Null when the line is scrolled out of view (or folded): nothing to draw then.
        if (textView.GetVisualLine(line.LineNumber) is not { } visual)
        {
            return;
        }
        // VisualTop is measured from the document's top; the view shows it shifted by the scroll position. The layer is
        // drawn in the VIEW's coordinates: 0..Bounds.Width is the visible width, also when scrolled sideways.
        double top = visual.VisualTop - textView.ScrollOffset.Y;
        drawingContext.FillRectangle(LineBrush, new Rect(0, top, textView.Bounds.Width, visual.Height));
        drawingContext.FillRectangle(BarBrush, new Rect(0, top, 3, visual.Height));
    }
}
