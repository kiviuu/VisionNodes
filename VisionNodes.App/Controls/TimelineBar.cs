using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace VisionNodes.App.Controls;

/// <summary>
/// One row of the profile's timeline: a faint track for the whole run and a bar for the part of it this node
/// took - so the rows together read like a small Gantt chart (who ran when, and how long).
/// </summary>
/// <remarks>
/// Drawn by hand in <see cref="Render"/> like <see cref="PortDot"/>: two rectangles do not need a template.
/// Start and Length are fractions of the run (0..1), so the bar scales with the column's width.
/// </remarks>
public sealed class TimelineBar : Control
{
    public static readonly StyledProperty<double> StartProperty =
        AvaloniaProperty.Register<TimelineBar, double>(nameof(Start));

    public static readonly StyledProperty<double> LengthProperty =
        AvaloniaProperty.Register<TimelineBar, double>(nameof(Length));

    public static readonly StyledProperty<IBrush?> FillProperty =
        AvaloniaProperty.Register<TimelineBar, IBrush?>(nameof(Fill), Brushes.Teal);

    static TimelineBar()
    {
        AffectsRender<TimelineBar>(StartProperty, LengthProperty, FillProperty);
    }

    /// <summary>Where the bar begins, as a fraction of the run.</summary>
    public double Start
    {
        get => GetValue(StartProperty);
        set => SetValue(StartProperty, value);
    }

    /// <summary>How long the bar is, as a fraction of the run; 0 = no bar (a node that did not run now).</summary>
    public double Length
    {
        get => GetValue(LengthProperty);
        set => SetValue(LengthProperty, value);
    }

    public IBrush? Fill
    {
        get => GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    private static readonly IBrush Track = new SolidColorBrush(Color.FromArgb(0x30, 0x80, 0x80, 0x80));

    public override void Render(DrawingContext context)
    {
        double width = Bounds.Width, height = Math.Min(8, Bounds.Height);
        double top = (Bounds.Height - height) / 2;
        context.FillRectangle(Track, new Rect(0, top, width, height), 2);
        if (Length <= 0)
        {
            return;
        }
        // At least 2 px: a node of a few microseconds is still visible as a tick.
        double x = Math.Clamp(Start, 0, 1) * width;
        double w = Math.Max(2, Math.Min(Length, 1) * width);
        context.FillRectangle(Fill ?? Brushes.Teal, new Rect(x, top, Math.Min(w, width - x + 2), height), 2);
    }
}
