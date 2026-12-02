using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace VisionNodes.App.Controls;

/// <summary>
/// A tiny line chart without axes: the evaluation times of the last changes, newest on the right. Enough to see
/// at a glance whether a slider drag stays smooth or a node suddenly makes everything slow.
/// </summary>
public sealed class Sparkline : Control
{
    public static readonly StyledProperty<IReadOnlyList<double>?> ValuesProperty =
        AvaloniaProperty.Register<Sparkline, IReadOnlyList<double>?>(nameof(Values));

    public static readonly StyledProperty<IBrush?> StrokeProperty =
        AvaloniaProperty.Register<Sparkline, IBrush?>(nameof(Stroke), Brushes.Teal);

    static Sparkline()
    {
        AffectsRender<Sparkline>(ValuesProperty, StrokeProperty);
    }

    /// <summary>The values, oldest first. A NEW list for every change: the binding passes on a new object only.</summary>
    public IReadOnlyList<double>? Values
    {
        get => GetValue(ValuesProperty);
        set => SetValue(ValuesProperty, value);
    }

    public IBrush? Stroke
    {
        get => GetValue(StrokeProperty);
        set => SetValue(StrokeProperty, value);
    }

    // How many values fit the width: a fixed number, so the chart does not stretch while it fills up.
    private const int Capacity = 60;

    private static readonly IBrush Background = new SolidColorBrush(Color.FromArgb(0x18, 0x80, 0x80, 0x80));

    public override void Render(DrawingContext context)
    {
        var area = new Rect(Bounds.Size);
        context.FillRectangle(Background, area, 3);
        IReadOnlyList<double>? values = Values;
        if (values is null || values.Count == 0)
        {
            return;
        }

        // Scale to the largest value shown (at least 1 ms, so a row of near-zero times stays near the bottom).
        double max = Math.Max(1, values.Max());
        double step = area.Width / (Capacity - 1);
        double left = area.Width - step * (values.Count - 1); // newest value at the right edge
        Point At(int i) => new(left + i * step, area.Height - 3 - (area.Height - 6) * values[i] / max);

        var pen = new Pen(Stroke ?? Brushes.Teal, 1.5);
        var geometry = new StreamGeometry();
        using (StreamGeometryContext path = geometry.Open())
        {
            path.BeginFigure(At(0), isFilled: false);
            for (int i = 1; i < values.Count; i++)
            {
                path.LineTo(At(i));
            }
            path.EndFigure(isClosed: false);
        }
        context.DrawGeometry(null, pen, geometry);
        context.DrawEllipse(Stroke, null, At(values.Count - 1), 2.5, 2.5); // the newest run
    }
}
