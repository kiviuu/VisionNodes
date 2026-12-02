using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace VisionNodes.App.Controls;

/// <summary>
/// A port circle split into one coloured segment per type: an input shows every type it ACCEPTS
/// (Image input: blue + gray + yellow), an output the type it GIVES. Rule for the user:
/// "the colour of an output must appear in the circle of the input".
/// </summary>
/// <remarks>
/// <para>
/// A custom control that draws itself. Instead of composing other controls in XAML, it overrides
/// <see cref="Render"/> and paints with a <see cref="DrawingContext"/> - the lowest level of Avalonia
/// drawing (lines, ellipses, geometries). Right tool for small graphics that do not need interaction.
/// </para>
/// <para>
/// Its inputs are <see cref="AvaloniaProperty">Avalonia properties</see> (StyledProperty), not plain
/// C# properties: only those can be targets of bindings and styles. <c>AffectsRender</c> tells Avalonia
/// to repaint the control whenever one of them changes.
/// </para>
/// </remarks>
public sealed class PortDot : Control
{
    public static readonly StyledProperty<IReadOnlyList<string>?> TypesProperty =
        AvaloniaProperty.Register<PortDot, IReadOnlyList<string>?>(nameof(Types));

    /// <summary>Filled segments (connected / palette) instead of a coloured ring (not connected).</summary>
    public static readonly StyledProperty<bool> IsFilledProperty =
        AvaloniaProperty.Register<PortDot, bool>(nameof(IsFilled));

    /// <summary>A white halo: "you can drop the wire here".</summary>
    public static readonly StyledProperty<bool> IsHighlightedProperty =
        AvaloniaProperty.Register<PortDot, bool>(nameof(IsHighlighted));

    public static readonly StyledProperty<double> RingThicknessProperty =
        AvaloniaProperty.Register<PortDot, double>(nameof(RingThickness), 2.5);

    // A static constructor runs once per type: the right place to declare which properties repaint.
    static PortDot()
    {
        AffectsRender<PortDot>(TypesProperty, IsFilledProperty, IsHighlightedProperty, RingThicknessProperty);
    }

    public IReadOnlyList<string>? Types
    {
        get => GetValue(TypesProperty);
        set => SetValue(TypesProperty, value);
    }

    public bool IsFilled
    {
        get => GetValue(IsFilledProperty);
        set => SetValue(IsFilledProperty, value);
    }

    public bool IsHighlighted
    {
        get => GetValue(IsHighlightedProperty);
        set => SetValue(IsHighlightedProperty, value);
    }

    public double RingThickness
    {
        get => GetValue(RingThicknessProperty);
        set => SetValue(RingThicknessProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        IReadOnlyList<string>? types = Types;
        var center = new Point(Bounds.Width / 2, Bounds.Height / 2);
        double outer = Math.Min(Bounds.Width, Bounds.Height) / 2;

        // No type at all: the "+" connector of a group's input / output point (a port that does not exist yet).
        if (types is null || types.Count == 0)
        {
            DrawPlus(context, center, outer);
            return;
        }

        // Highlight: a halo around the dot, the dot itself a bit smaller to make room for it.
        double radius = outer;
        if (IsHighlighted)
        {
            context.DrawEllipse(null, new Pen(new SolidColorBrush(Colors.White, 0.9), 2), center, outer - 1, outer - 1);
            radius = outer - 3.5;
        }

        double thickness = RingThickness;
        double sweep = 360.0 / types.Count;
        for (int i = 0; i < types.Count; i++)
        {
            IBrush brush = PortTypeStyle.Brush(types[i]);
            double start = -90 + i * sweep; // first segment starts at the top, going clockwise

            if (IsFilled)
            {
                DrawWedge(context, brush, center, radius, start, sweep);
            }
            else
            {
                // A ring: the arc runs through the middle of the stroke, hence radius - thickness / 2.
                DrawArc(context, new Pen(brush, thickness), center, radius - thickness / 2, start, sweep);
            }
        }
    }

    /// <summary>A grey ring with a plus inside - halo included, like the other dots, while a wire may land here.</summary>
    private void DrawPlus(DrawingContext context, Point center, double outer)
    {
        var grey = new Pen(new SolidColorBrush(Color.FromRgb(0x8B, 0x94, 0x9E)), 1.5);
        double radius = outer - 1;
        if (IsHighlighted)
        {
            context.DrawEllipse(null, new Pen(new SolidColorBrush(Colors.White, 0.9), 2), center, outer - 1, outer - 1);
            radius = outer - 3.5;
        }
        context.DrawEllipse(null, grey, center, radius - 0.75, radius - 0.75);
        double arm = radius * 0.5;
        context.DrawLine(grey, new Point(center.X - arm, center.Y), new Point(center.X + arm, center.Y));
        context.DrawLine(grey, new Point(center.X, center.Y - arm), new Point(center.X, center.Y + arm));
    }

    private static Point OnCircle(Point center, double radius, double degrees)
    {
        double radians = degrees * Math.PI / 180;
        return new Point(center.X + radius * Math.Cos(radians), center.Y + radius * Math.Sin(radians));
    }

    /// <summary>A pie slice. A full circle cannot be drawn as one arc (start = end), so it is an ellipse.</summary>
    private static void DrawWedge(DrawingContext context, IBrush brush, Point center, double radius, double start, double sweep)
    {
        if (sweep >= 360)
        {
            context.DrawEllipse(brush, null, center, radius, radius);
            return;
        }
        // StreamGeometry: a path described with "move to / line to / arc to" commands.
        var geometry = new StreamGeometry();
        using (StreamGeometryContext path = geometry.Open())
        {
            path.BeginFigure(center, isFilled: true);
            path.LineTo(OnCircle(center, radius, start));
            path.ArcTo(OnCircle(center, radius, start + sweep), new Size(radius, radius), 0,
                isLargeArc: sweep > 180, SweepDirection.Clockwise);
            path.EndFigure(isClosed: true);
        }
        context.DrawGeometry(brush, null, geometry);
    }

    private static void DrawArc(DrawingContext context, Pen pen, Point center, double radius, double start, double sweep)
    {
        if (sweep >= 360)
        {
            context.DrawEllipse(null, pen, center, radius, radius);
            return;
        }
        var geometry = new StreamGeometry();
        using (StreamGeometryContext path = geometry.Open())
        {
            path.BeginFigure(OnCircle(center, radius, start), isFilled: false);
            path.ArcTo(OnCircle(center, radius, start + sweep), new Size(radius, radius), 0,
                isLargeArc: sweep > 180, SweepDirection.Clockwise);
            path.EndFigure(isClosed: false);
        }
        context.DrawGeometry(null, pen, geometry);
    }
}
