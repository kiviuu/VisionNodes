using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using VisionNodes.App.ViewModels;
using VisionNodes.Core.Algorithms;

namespace VisionNodes.App.Controls;

/// <summary>
/// The picture of the review window with its objects as boxes - and the mouse work on them: a click selects, a drag
/// on empty picture draws a new box, a drag inside the selected box moves it, a drag on one of its handles resizes it,
/// a right-click removes (or restores) a box.
/// </summary>
/// <remarks>
/// <para>
/// A plain Control that draws itself (Render) instead of one control per box: a frame can have dozens of objects,
/// and the boxes, handles and labels are simple shapes. The picture is fitted into the control (Uniform); all the
/// work is done in IMAGE pixels, converted from and to the control's coordinates in one place.
/// </para>
/// <para>
/// While dragging, the box follows the mouse here only (<see cref="_dragBox"/>); the change goes to the window
/// (<see cref="IAnnotationEditing"/>) once, on release - one correction, one undo step.
/// </para>
/// </remarks>
public sealed class AnnotationCanvas : Control
{
    public static readonly StyledProperty<Bitmap?> SourceProperty =
        AvaloniaProperty.Register<AnnotationCanvas, Bitmap?>(nameof(Source));

    public static readonly StyledProperty<IEnumerable<ReviewObjectViewModel>?> ObjectsProperty =
        AvaloniaProperty.Register<AnnotationCanvas, IEnumerable<ReviewObjectViewModel>?>(nameof(Objects));

    public static readonly StyledProperty<ReviewObjectViewModel?> SelectedProperty =
        AvaloniaProperty.Register<AnnotationCanvas, ReviewObjectViewModel?>(nameof(Selected));

    public static readonly StyledProperty<IAnnotationEditing?> EditorProperty =
        AvaloniaProperty.Register<AnnotationCanvas, IAnnotationEditing?>(nameof(Editor));

    /// <summary>The colour of a box being drawn: the class new boxes get.</summary>
    public static readonly StyledProperty<Color> DrawColorProperty =
        AvaloniaProperty.Register<AnnotationCanvas, Color>(nameof(DrawColor), Colors.Orange);

    private const double HandleSize = 8;   // control pixels
    private const int MinBoxPixels = 3;    // image pixels: a smaller drag is a click, not a box

    private enum DragMode { None, Draw, Move, Resize }

    private DragMode _mode;
    private Point _start;                  // image pixels, where the drag began
    private AnnotationBox _startBox;       // the box being moved / resized, as it was
    private int _handle;                   // 0..7: which handle (corners and edge middles)
    private AnnotationBox? _dragBox;       // the box as it follows the mouse
    private ReviewObjectViewModel? _dragged;

    static AnnotationCanvas()
    {
        AffectsRender<AnnotationCanvas>(SourceProperty, ObjectsProperty, SelectedProperty, DrawColorProperty);
        FocusableProperty.OverrideDefaultValue<AnnotationCanvas>(true);
    }

    public AnnotationCanvas() => ClipToBounds = true;

    public Bitmap? Source
    {
        get => GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    public IEnumerable<ReviewObjectViewModel>? Objects
    {
        get => GetValue(ObjectsProperty);
        set => SetValue(ObjectsProperty, value);
    }

    public ReviewObjectViewModel? Selected
    {
        get => GetValue(SelectedProperty);
        set => SetValue(SelectedProperty, value);
    }

    public IAnnotationEditing? Editor
    {
        get => GetValue(EditorProperty);
        set => SetValue(EditorProperty, value);
    }

    public Color DrawColor
    {
        get => GetValue(DrawColorProperty);
        set => SetValue(DrawColorProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        // The list is rebuilt in place (ObservableCollection): redraw when it changes, not only when it is replaced.
        if (change.Property == ObjectsProperty)
        {
            if (change.OldValue is INotifyCollectionChanged old)
            {
                old.CollectionChanged -= OnObjectsChanged;
            }
            if (change.NewValue is INotifyCollectionChanged current)
            {
                current.CollectionChanged += OnObjectsChanged;
            }
        }
    }

    private void OnObjectsChanged(object? sender, NotifyCollectionChangedEventArgs e) => InvalidateVisual();

    // ---- image <-> control coordinates ----

    /// <summary>Where the picture is drawn (fitted, centred) and how much it is scaled.</summary>
    private (Rect Area, double Scale) Fit()
    {
        if (Source is not { } source || source.PixelSize.Width == 0 || source.PixelSize.Height == 0)
        {
            return (default, 0);
        }
        double scale = Math.Min(Bounds.Width / source.PixelSize.Width, Bounds.Height / source.PixelSize.Height);
        double width = source.PixelSize.Width * scale, height = source.PixelSize.Height * scale;
        return (new Rect((Bounds.Width - width) / 2, (Bounds.Height - height) / 2, width, height), scale);
    }

    private Rect ToControl(AnnotationBox box)
    {
        (Rect area, double scale) = Fit();
        return new Rect(area.X + box.X * scale, area.Y + box.Y * scale, box.Width * scale, box.Height * scale);
    }

    private Point ToImage(Point point)
    {
        (Rect area, double scale) = Fit();
        return scale <= 0 ? default : new Point((point.X - area.X) / scale, (point.Y - area.Y) / scale);
    }

    /// <summary>A box between two image points, clipped to the picture.</summary>
    private AnnotationBox BoxBetween(Point a, Point b)
    {
        int width = Source?.PixelSize.Width ?? 0, height = Source?.PixelSize.Height ?? 0;
        int x1 = Math.Clamp((int)Math.Round(Math.Min(a.X, b.X)), 0, width), x2 = Math.Clamp((int)Math.Round(Math.Max(a.X, b.X)), 0, width);
        int y1 = Math.Clamp((int)Math.Round(Math.Min(a.Y, b.Y)), 0, height), y2 = Math.Clamp((int)Math.Round(Math.Max(a.Y, b.Y)), 0, height);
        return new AnnotationBox(x1, y1, x2 - x1, y2 - y1);
    }

    // ---- drawing ----

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(new SolidColorBrush(Color.FromArgb(40, 128, 128, 128)), new Rect(Bounds.Size));
        if (Source is not { } source)
        {
            return;
        }
        (Rect area, _) = Fit();
        context.DrawImage(source, new Rect(0, 0, source.PixelSize.Width, source.PixelSize.Height), area);

        foreach (ReviewObjectViewModel o in Objects ?? [])
        {
            AnnotationBox box = ReferenceEquals(o, _dragged) && _dragBox is { } moving ? moving : o.Box;
            DrawBox(context, o, ToControl(box), ReferenceEquals(o, Selected));
        }
        if (_mode == DragMode.Draw && _dragBox is { } drawn)
        {
            context.DrawRectangle(null, new Pen(new SolidColorBrush(DrawColor), 2, DashStyle.Dash), ToControl(drawn));
        }
    }

    private void DrawBox(DrawingContext context, ReviewObjectViewModel o, Rect rect, bool selected)
    {
        Color colour = o.IsRemoved ? Color.FromRgb(150, 150, 150) : o.Class.Color;
        var brush = new SolidColorBrush(colour);
        // Removed: dashed and crossed out (still there, so it can be restored). Added: lightly filled.
        var pen = new Pen(brush, selected ? 3 : 2, o.IsRemoved ? DashStyle.Dash : null);
        if (o.IsAdded)
        {
            context.FillRectangle(new SolidColorBrush(colour, 0.18), rect);
        }
        context.DrawRectangle(null, pen, rect);
        if (o.IsRemoved)
        {
            var thin = new Pen(brush, 1);
            context.DrawLine(thin, rect.TopLeft, rect.BottomRight);
            context.DrawLine(thin, rect.TopRight, rect.BottomLeft);
        }

        // The class name above the box (inside it when there is no room above).
        string label = o.Class.Name + (o.IsChanged ? " *" : "");
        var text = new FormattedText(label, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface.Default, 12, Brushes.White);
        double y = rect.Y - text.Height - 2 >= 0 ? rect.Y - text.Height - 2 : rect.Y + 2;
        var background = new Rect(rect.X, y, text.Width + 6, text.Height + 1);
        context.FillRectangle(new SolidColorBrush(colour, o.IsRemoved ? 0.5 : 0.85), background);
        context.DrawText(text, new Point(rect.X + 3, y));

        if (selected && !o.IsRemoved)
        {
            foreach (Point handle in Handles(rect))
            {
                var square = new Rect(handle.X - HandleSize / 2, handle.Y - HandleSize / 2, HandleSize, HandleSize);
                context.FillRectangle(Brushes.White, square);
                context.DrawRectangle(null, new Pen(brush, 1), square);
            }
        }
    }

    /// <summary>The 8 handles: corners (0-3) and the middles of the edges (4-7).</summary>
    private static Point[] Handles(Rect r) =>
    [
        r.TopLeft, r.TopRight, r.BottomRight, r.BottomLeft,
        new(r.Center.X, r.Top), new(r.Right, r.Center.Y), new(r.Center.X, r.Bottom), new(r.Left, r.Center.Y)
    ];

    // ---- the mouse ----

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (Source is null || Editor is not { } editor)
        {
            return;
        }
        Focus();
        Point at = e.GetPosition(this);
        Point image = ToImage(at);
        PointerPointProperties buttons = e.GetCurrentPoint(this).Properties;
        ReviewObjectViewModel? hit = HitTest(image);

        if (buttons.IsRightButtonPressed)
        {
            if (hit is not null)
            {
                editor.ToggleRemoved(hit); // quick removal without selecting first
            }
            e.Handled = true;
            return;
        }
        if (!buttons.IsLeftButtonPressed)
        {
            return;
        }

        // A handle of the selected box: resize. Inside a box: select it (and move it). Elsewhere: draw a new one.
        if (Selected is { IsRemoved: false } selected && HandleAt(ToControl(selected.Box), at) is { } handle)
        {
            Begin(DragMode.Resize, selected, image);
            _handle = handle;
        }
        else if (hit is not null)
        {
            editor.Select(hit);
            if (!hit.IsRemoved)
            {
                Begin(DragMode.Move, hit, image);
            }
        }
        else
        {
            editor.Select(null);
            Begin(DragMode.Draw, null, image);
        }
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    private void Begin(DragMode mode, ReviewObjectViewModel? target, Point image)
    {
        _mode = mode;
        _dragged = target;
        _start = image;
        _startBox = target?.Box ?? default;
        _dragBox = null;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_mode == DragMode.None)
        {
            Cursor = Selected is { IsRemoved: false } s && HandleAt(ToControl(s.Box), e.GetPosition(this)) is not null
                ? new Cursor(StandardCursorType.SizeAll)
                : Cursor.Default;
            return;
        }
        Point image = ToImage(e.GetPosition(this));
        _dragBox = _mode switch
        {
            DragMode.Draw => BoxBetween(_start, image),
            DragMode.Move => Moved(image),
            DragMode.Resize => Resized(image),
            _ => null
        };
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_mode == DragMode.None)
        {
            return;
        }
        DragMode mode = _mode;
        ReviewObjectViewModel? target = _dragged;
        AnnotationBox? box = _dragBox;
        _mode = DragMode.None;
        _dragged = null;
        _dragBox = null;
        e.Pointer.Capture(null);

        if (box is { } result && Editor is { } editor)
        {
            if (mode == DragMode.Draw && result.Width >= MinBoxPixels && result.Height >= MinBoxPixels)
            {
                editor.Draw(result);
            }
            else if (mode is DragMode.Move or DragMode.Resize && target is not null && result != _startBox
                     && result.Width >= 1 && result.Height >= 1)
            {
                editor.ChangeBox(target, result);
            }
        }
        InvalidateVisual();
    }

    /// <summary>The box moved by the mouse's way since the press, kept inside the picture.</summary>
    private AnnotationBox Moved(Point image)
    {
        int width = Source!.PixelSize.Width, height = Source.PixelSize.Height;
        int x = Math.Clamp(_startBox.X + (int)Math.Round(image.X - _start.X), 0, Math.Max(0, width - _startBox.Width));
        int y = Math.Clamp(_startBox.Y + (int)Math.Round(image.Y - _start.Y), 0, Math.Max(0, height - _startBox.Height));
        return _startBox with { X = x, Y = y };
    }

    /// <summary>The box with the dragged handle's corner or edge at the mouse; the opposite side stays.</summary>
    private AnnotationBox Resized(Point image)
    {
        double left = _startBox.X, top = _startBox.Y, right = _startBox.X + _startBox.Width, bottom = _startBox.Y + _startBox.Height;
        switch (_handle)
        {
            case 0: left = image.X; top = image.Y; break;
            case 1: right = image.X; top = image.Y; break;
            case 2: right = image.X; bottom = image.Y; break;
            case 3: left = image.X; bottom = image.Y; break;
            case 4: top = image.Y; break;
            case 5: right = image.X; break;
            case 6: bottom = image.Y; break;
            case 7: left = image.X; break;
        }
        return BoxBetween(new Point(left, top), new Point(right, bottom)); // dragged past the other side: flips
    }

    private int? HandleAt(Rect box, Point at)
    {
        Point[] handles = Handles(box);
        for (int i = 0; i < handles.Length; i++)
        {
            if (Math.Abs(handles[i].X - at.X) <= HandleSize && Math.Abs(handles[i].Y - at.Y) <= HandleSize)
            {
                return i;
            }
        }
        return null;
    }

    /// <summary>The box under an image point: the smallest one, so a small object inside a large one can be picked.</summary>
    private ReviewObjectViewModel? HitTest(Point image) =>
        (Objects ?? []).Where(o => o.Box.ToRect().Contains(new OpenCvSharp.Point((int)image.X, (int)image.Y)))
            .OrderBy(o => (long)o.Box.Width * o.Box.Height)
            .FirstOrDefault();
}
