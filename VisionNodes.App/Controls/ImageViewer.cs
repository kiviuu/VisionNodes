using System;
using System.Collections.Generic;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;

namespace VisionNodes.App.Controls;

/// <summary>What the left mouse button does in an <see cref="ImageViewer"/>.</summary>
public enum ImagePickMode
{
    /// <summary>Pans the image (the normal viewer).</summary>
    None,

    /// <summary>A click picks one pixel.</summary>
    Point,

    /// <summary>A drag picks a rectangle.</summary>
    Rectangle,

    /// <summary>A drag paints a brush stroke (Ctrl + drag: erases); <see cref="ImageViewer.BrushRadius"/> is its size.</summary>
    Paint
}

/// <summary>What a pick does with what is already picked - chosen by the keys held at the click.</summary>
/// <remarks>The same keys as in GIMP's selection tools: Shift adds, Ctrl subtracts.</remarks>
public enum PickAction
{
    /// <summary>Plain click / drag: only the new pick remains.</summary>
    Replace,

    /// <summary>Shift: one more next to the existing ones.</summary>
    Add,

    /// <summary>
    /// Ctrl (Cmd on macOS, where Ctrl + click is the system's "right click"): remove what was clicked.
    /// </summary>
    Remove
}

/// <summary>What the user picked in an <see cref="ImageViewer"/>: the parameter of its PickCommand.</summary>
/// <param name="Region">In image pixels; a point has size 0.</param>
/// <param name="Action">Replace, add or remove (see <see cref="PickAction"/>); painting: Add = paint, Remove = erase.</param>
/// <param name="Path">Painting only: every image pixel the mouse went through, in order - also beyond the image's edge.</param>
public readonly record struct ImagePick(PixelRect Region, PickAction Action, IReadOnlyList<PixelPoint>? Path = null);

/// <summary>
/// Shows a bitmap that can be zoomed (mouse wheel, around the cursor) and panned (drag with the left,
/// middle or right button), and reports which image pixel is under the mouse. Double-click = fit to the view.
/// With <see cref="PickMode"/> set, the left button instead picks a point or drags a rectangle in image
/// pixels and hands it to <see cref="PickCommand"/>.
/// </summary>
/// <remarks>
/// <para>
/// Like PortDot, a control that draws itself in <see cref="Render"/>, here with one DrawImage call:
/// the whole zoom/pan state is just two numbers - the scale and where the image's top-left corner is.
/// Compared with an Image inside a ScrollViewer this gives zooming around the cursor, no scrollbars and
/// full control over how pixels are drawn when magnified.
/// </para>
/// <para>
/// The view state (zoom, offset) lives HERE, not in a ViewModel: it is pure presentation, nothing else
/// in the app depends on it. Only the results that matter to the app go out: the hovered pixel through
/// <see cref="HoveredPixel"/>, a picked point / rectangle through <see cref="PickCommand"/>.
/// </para>
/// </remarks>
public sealed class ImageViewer : Control
{
    private const double WheelZoomFactor = 1.25; // one wheel notch
    private const double MaxDeviceZoom = 64;     // one image pixel = at most 64 x 64 screen pixels
    private const double MinVisible = 32;        // panning never pushes the image completely out of view
    private const double ScrollStep = 50;        // DIPs per scroll unit when two fingers pan (as Avalonia's ScrollViewer)

    // The marker is drawn twice: a wide dark line under a narrow bright one, so it stays visible on any
    // image - dark, bright or colourful. Immutable pens and brushes can be shared by all viewers safely.
    private static readonly ImmutablePen MarkerShadow = new(new ImmutableSolidColorBrush(Color.FromArgb(200, 0, 0, 0)), 3);
    private static readonly ImmutablePen MarkerLine = new(new ImmutableSolidColorBrush(Color.FromRgb(255, 210, 0)), 1.5);

    public static readonly StyledProperty<Bitmap?> SourceProperty =
        AvaloniaProperty.Register<ImageViewer, Bitmap?>(nameof(Source));

    /// <summary>
    /// A second, partly transparent bitmap drawn over <see cref="Source"/> with the same zoom and position
    /// (e.g. a mask tinted in colour). Drawn only when it has the same pixel size as the image.
    /// </summary>
    public static readonly StyledProperty<Bitmap?> OverlayProperty =
        AvaloniaProperty.Register<ImageViewer, Bitmap?>(nameof(Overlay));

    /// <summary>
    /// "AddOwner": reuse Panel's Background property (same name, type, default) instead of declaring a new
    /// one. A background also makes the whole area hit-testable: without anything drawn under the mouse,
    /// a control receives no pointer events there.
    /// </summary>
    public static readonly StyledProperty<IBrush?> BackgroundProperty =
        Panel.BackgroundProperty.AddOwner<ImageViewer>();

    public static readonly StyledProperty<ImagePickMode> PickModeProperty =
        AvaloniaProperty.Register<ImageViewer, ImagePickMode>(nameof(PickMode));

    /// <summary>
    /// The current points / rectangle to show, in image pixels (a point has size 0). Drawn only in a pick mode.
    /// </summary>
    public static readonly StyledProperty<IReadOnlyList<PixelRect>?> MarkersProperty =
        AvaloniaProperty.Register<ImageViewer, IReadOnlyList<PixelRect>?>(nameof(Markers));

    /// <summary>
    /// Run with an <see cref="ImagePick"/> when the user releases the button: the picked region, and what to do
    /// with it (replace / add / remove, from the keys held).
    /// </summary>
    /// <remarks>
    /// An ICommand property, the same pattern as Button.Command: the control does not know what a pick
    /// MEANS, it only reports it. The ViewModel binds its own command here and decides the rest (which
    /// parameters, the undo step, re-evaluation). A plain C# event would need code-behind to forward it.
    /// </remarks>
    /// <summary>
    /// Viewers with the same link share their zoom and position (side-by-side comparison). Null = on its own.
    /// </summary>
    public static readonly StyledProperty<ImageViewLink?> LinkProperty =
        AvaloniaProperty.Register<ImageViewer, ImageViewLink?>(nameof(Link));

    /// <summary>
    /// "Wipe" comparison: the <see cref="Overlay"/> is drawn only RIGHT of this fraction of the image's width
    /// (0..1), with a line at the split - left of it the image, right of it the overlay. Null = the whole overlay.
    /// </summary>
    public static readonly StyledProperty<double?> WipeFractionProperty =
        AvaloniaProperty.Register<ImageViewer, double?>(nameof(WipeFraction));

    public static readonly StyledProperty<ICommand?> PickCommandProperty =
        AvaloniaProperty.Register<ImageViewer, ICommand?>(nameof(PickCommand));

    /// <summary>Paint mode: the brush radius in IMAGE pixels (the circle under the mouse grows with the zoom).</summary>
    public static readonly StyledProperty<int> BrushRadiusProperty =
        AvaloniaProperty.Register<ImageViewer, int>(nameof(BrushRadius), 1);

    // The stroke being painted: translucent, so the image stays visible under it; the eraser in dark grey.
    private static readonly ImmutableSolidColorBrush PaintBrush = new(Color.FromArgb(150, 255, 150, 0));
    private static readonly ImmutableSolidColorBrush EraseBrush = new(Color.FromArgb(150, 40, 40, 40));

    /// <summary>
    /// Image coordinates of the pixel under the mouse, null when the mouse is not over the image.
    /// </summary>
    /// <remarks>
    /// A DirectProperty: an Avalonia property backed by a normal C# field (no styling, no value priorities).
    /// Right for values the control computes itself. It is read-only (no setter), so XAML can only bind it
    /// with Mode=OneWayToSource: the CONTROL writes, the ViewModel receives.
    /// </remarks>
    public static readonly DirectProperty<ImageViewer, PixelPoint?> HoveredPixelProperty =
        AvaloniaProperty.RegisterDirect<ImageViewer, PixelPoint?>(nameof(HoveredPixel), viewer => viewer.HoveredPixel);

    /// <summary>Zoom in % of SCREEN pixels: 100 = one image pixel is one physical screen pixel.</summary>
    public static readonly DirectProperty<ImageViewer, double> ZoomPercentProperty =
        AvaloniaProperty.RegisterDirect<ImageViewer, double>(nameof(ZoomPercent), viewer => viewer.ZoomPercent);

    private double _zoom = 1;          // layout units (DIPs) per image pixel
    private double _offsetX, _offsetY; // position of the image's top-left corner inside the control, in DIPs
    private bool _fitToView = true;    // keep fitting on resize until the user zooms or pans
    private PixelSize _imageSize;      // size of the image shown last: a new image of the same size keeps the view
    private Point? _dragStart;
    private (double X, double Y) _dragStartOffset;
    private Point? _lastPointer;
    private PixelPoint? _hoveredPixel;
    private double _zoomPercent = 100;
    private PixelPoint? _pickStart;    // where the left button went down while picking; null = no pick in progress
    private PixelPoint _pickCurrent;   // where the mouse is during that pick (clamped to the image)
    private PickAction _pickAction;    // decided by the keys held when the pick started
    private List<PixelPoint>? _strokePath; // Paint: the pixels of the stroke in progress; null = not painting
    private readonly TouchpadScrollDetector _touchpad = new(); // two fingers (pan) or a mouse wheel (zoom)?

    static ImageViewer()
    {
        AffectsRender<ImageViewer>(SourceProperty, OverlayProperty, BackgroundProperty, PickModeProperty, MarkersProperty,
            WipeFractionProperty, BrushRadiusProperty);
    }

    public ImageViewer()
    {
        ClipToBounds = true; // a zoomed-in image must not draw over the neighbouring panels

        // Pinch on a macOS trackpad. There is no "OnPointerTouchPadGestureMagnify" method to override, so the
        // routed event is subscribed like any other. (On Windows a touchpad pinch arrives as Ctrl + wheel
        // instead - handled in OnPointerWheelChanged.)
        AddHandler(PointerTouchPadGestureMagnifyEvent, OnTouchPadMagnify);
    }

    public Bitmap? Source
    {
        get => GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    public Bitmap? Overlay
    {
        get => GetValue(OverlayProperty);
        set => SetValue(OverlayProperty, value);
    }

    public IBrush? Background
    {
        get => GetValue(BackgroundProperty);
        set => SetValue(BackgroundProperty, value);
    }

    public ImagePickMode PickMode
    {
        get => GetValue(PickModeProperty);
        set => SetValue(PickModeProperty, value);
    }

    public IReadOnlyList<PixelRect>? Markers
    {
        get => GetValue(MarkersProperty);
        set => SetValue(MarkersProperty, value);
    }

    public ImageViewLink? Link
    {
        get => GetValue(LinkProperty);
        set => SetValue(LinkProperty, value);
    }

    public double? WipeFraction
    {
        get => GetValue(WipeFractionProperty);
        set => SetValue(WipeFractionProperty, value);
    }

    public ICommand? PickCommand
    {
        get => GetValue(PickCommandProperty);
        set => SetValue(PickCommandProperty, value);
    }

    public int BrushRadius
    {
        get => GetValue(BrushRadiusProperty);
        set => SetValue(BrushRadiusProperty, value);
    }

    public PixelPoint? HoveredPixel
    {
        get => _hoveredPixel;
        private set => SetAndRaise(HoveredPixelProperty, ref _hoveredPixel, value);
    }

    public double ZoomPercent
    {
        get => _zoomPercent;
        private set => SetAndRaise(ZoomPercentProperty, ref _zoomPercent, value);
    }

    /// <summary>
    /// Physical pixels per layout unit: 1 on a 100 % display, 1.5 with Windows scaling at 150 %.
    /// Avalonia lays out in device-independent units (DIPs), so "1:1" has to take this into account.
    /// </summary>
    private double Scaling => TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;

    /// <summary>Scales the image so that it fits into the control, centred (also small images are enlarged).</summary>
    public void ZoomToFit()
    {
        _fitToView = true;
        if (!HasImageAndSize())
        {
            return; // fitted later, when the control gets a size (OnSizeChanged)
        }
        _zoom = FitZoom();
        _offsetX = (Bounds.Width - _imageSize.Width * _zoom) / 2;
        _offsetY = (Bounds.Height - _imageSize.Height * _zoom) / 2;
        ViewChanged();
    }

    /// <summary>One image pixel = one physical screen pixel, keeping the centre of the view where it is.</summary>
    public void ZoomToActualPixels()
    {
        if (HasImageAndSize())
        {
            ZoomAround(new Point(Bounds.Width / 2, Bounds.Height / 2), 1 / Scaling);
        }
    }

    public override void Render(DrawingContext context)
    {
        if (Background is { } background)
        {
            context.FillRectangle(background, new Rect(Bounds.Size));
        }
        if (Source is not { } bitmap)
        {
            return;
        }

        Point corner = SnappedCorner();
        var destination = new Rect(corner, new Size(_imageSize.Width * _zoom, _imageSize.Height * _zoom));

        // How pixels are drawn when the image is scaled:
        // - magnified: None = nearest neighbour - every image pixel becomes a sharp square. That is the
        //   point of an inspection tool; smoothing would invent colours that are not in the image.
        // - reduced: MediumQuality = bilinear with mipmaps (pre-shrunk copies) - no shimmering and moire
        //   from skipped pixels, and cheap enough to redraw at every pan step.
        BitmapInterpolationMode mode = _zoom * Scaling >= 1
            ? BitmapInterpolationMode.None
            : BitmapInterpolationMode.MediumQuality;
        using (context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = mode }))
        {
            // Source rectangle in the bitmap's own units: our bitmaps have 96 DPI, so units = pixels.
            context.DrawImage(bitmap, new Rect(bitmap.Size), destination);
            // Into the SAME destination rectangle, so overlay pixel (x, y) lands exactly on image pixel (x, y).
            // Its transparent pixels let the image show through.
            if (Overlay is { } overlay && overlay.PixelSize == _imageSize)
            {
                if (WipeFraction is { } fraction)
                {
                    // Wipe: only the part right of the split. PushClip limits all drawing to a rectangle
                    // until it is disposed - the overlay is simply cut off at the line.
                    double splitX = destination.X + destination.Width * Math.Clamp(fraction, 0, 1);
                    using (context.PushClip(new Rect(splitX, destination.Y, Math.Max(0, destination.Right - splitX), destination.Height)))
                    {
                        context.DrawImage(overlay, new Rect(overlay.Size), destination);
                    }
                }
                else
                {
                    context.DrawImage(overlay, new Rect(overlay.Size), destination);
                }
            }
        }
        if (WipeFraction is { } wipe && Overlay is not null)
        {
            // The split line over the whole height of the control, in the marker's two-tone style.
            double x = destination.X + destination.Width * Math.Clamp(wipe, 0, 1);
            context.DrawLine(MarkerShadow, new Point(x, 0), new Point(x, Bounds.Height));
            context.DrawLine(MarkerLine, new Point(x, 0), new Point(x, Bounds.Height));
        }
        DrawPickMarker(context, corner);
    }

    /// <summary>
    /// Draws the current <see cref="Markers"/> and the pick in progress: an ADDING pick next to the existing
    /// markers, a replacing one alone (it is about to replace them), a removing one not at all (it only
    /// points at something that exists).
    /// </summary>
    private void DrawPickMarker(DrawingContext context, Point corner)
    {
        if (PickMode == ImagePickMode.None)
        {
            return;
        }
        if (PickMode == ImagePickMode.Paint)
        {
            DrawPaint(context, corner);
            return;
        }
        bool showExisting = _pickStart is null || _pickAction != PickAction.Replace;
        if (showExisting && Markers is { } markers)
        {
            foreach (PixelRect marker in markers)
            {
                DrawMarker(context, corner, marker);
            }
        }
        if (_pickStart is { } start && _pickAction != PickAction.Remove)
        {
            DrawMarker(context, corner, DraggedRegion(start));
        }
    }

    private void DrawMarker(DrawingContext context, Point corner, PixelRect region)
    {
        if (PickMode == ImagePickMode.Point)
        {
            // A cross around the CENTRE of the pixel, with arms of a fixed screen length (not scaled with
            // the zoom: at 64x a scaled cross would be huge, at 10 % invisible). The gap keeps the pixel
            // itself visible.
            const double Arm = 9, Gap = 3;
            var centre = new Point(corner.X + (region.X + 0.5) * _zoom, corner.Y + (region.Y + 0.5) * _zoom);
            foreach (ImmutablePen pen in new[] { MarkerShadow, MarkerLine })
            {
                context.DrawLine(pen, centre + new Vector(-Arm, 0), centre + new Vector(-Gap, 0));
                context.DrawLine(pen, centre + new Vector(Gap, 0), centre + new Vector(Arm, 0));
                context.DrawLine(pen, centre + new Vector(0, -Arm), centre + new Vector(0, -Gap));
                context.DrawLine(pen, centre + new Vector(0, Gap), centre + new Vector(0, Arm));
            }
        }
        else
        {
            // Image pixels -> control units: the same "corner + pixel * zoom" as for the image itself.
            var rect = new Rect(corner.X + region.X * _zoom, corner.Y + region.Y * _zoom,
                region.Width * _zoom, region.Height * _zoom);
            context.DrawRectangle(null, MarkerShadow, rect);
            context.DrawRectangle(null, MarkerLine, rect);
        }
    }

    /// <summary>
    /// Paint mode: the stroke in progress (until the node has drawn it into its mask, after the release) and the brush
    /// - a circle of the brush's size on the IMAGE around the mouse, so you see what a stroke will cover.
    /// </summary>
    private void DrawPaint(DrawingContext context, Point corner)
    {
        // The middle of an image pixel in control units: strokes go through pixel centres, like OpenCV's.
        Point Centre(PixelPoint p) => new(corner.X + (p.X + 0.5) * _zoom, corner.Y + (p.Y + 0.5) * _zoom);
        double width = (2 * Math.Max(1, BrushRadius) + 1) * _zoom;

        if (_strokePath is { Count: > 0 } path)
        {
            IBrush brush = _pickAction == PickAction.Remove ? EraseBrush : PaintBrush;
            if (path.Count == 1)
            {
                context.DrawEllipse(brush, null, Centre(path[0]), width / 2, width / 2);
            }
            else
            {
                // One geometry with round caps and joins: what a round brush leaves, without darker overlaps.
                var geometry = new StreamGeometry();
                using (StreamGeometryContext figure = geometry.Open())
                {
                    figure.BeginFigure(Centre(path[0]), isFilled: false);
                    for (int i = 1; i < path.Count; i++)
                    {
                        figure.LineTo(Centre(path[i]));
                    }
                    figure.EndFigure(isClosed: false);
                }
                context.DrawGeometry(null, new Pen(brush, width, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), geometry);
            }
        }

        if (_lastPointer is { } mouse && Source is not null)
        {
            // The two-tone marker style: visible on dark and on bright images.
            context.DrawEllipse(null, MarkerShadow, mouse, width / 2, width / 2);
            context.DrawEllipse(null, MarkerLine, mouse, width / 2, width / 2);
        }
    }

    /// <summary>The image pixel under a point of the control - also outside the image (painting over the edge).</summary>
    private PixelPoint ImageCoordinateAt(Point position)
    {
        Point corner = SnappedCorner();
        return new PixelPoint((int)Math.Floor((position.X - corner.X) / _zoom), (int)Math.Floor((position.Y - corner.Y) / _zoom));
    }

    /// <summary>What a pick from <paramref name="start"/> to the current mouse position gives.</summary>
    private PixelRect DraggedRegion(PixelPoint start)
    {
        if (PickMode == ImagePickMode.Point)
        {
            return new PixelRect(_pickCurrent.X, _pickCurrent.Y, 0, 0); // the point follows the mouse until release
        }
        // Both corner pixels belong to the rectangle: from x = 10 to x = 12 is 3 pixels wide.
        // Min/Abs: the drag may go in any direction (up-left as well as down-right).
        int left = Math.Min(start.X, _pickCurrent.X), top = Math.Min(start.Y, _pickCurrent.Y);
        return new PixelRect(left, top, Math.Abs(_pickCurrent.X - start.X) + 1, Math.Abs(_pickCurrent.Y - start.Y) + 1);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == LinkProperty)
        {
            (change.OldValue as ImageViewLink)?.Remove(this);
            (change.NewValue as ImageViewLink)?.Add(this);
            return;
        }
        if (change.Property == PickModeProperty)
        {
            _pickStart = null; // a pick in progress belonged to the old mode
            _strokePath = null;
            UpdateCursor();
            return;
        }
        if (change.Property != SourceProperty)
        {
            return;
        }

        // A new evaluation result arrives after EVERY parameter change. With the same size it keeps the
        // view, so you can zoom into a detail and move a slider while watching it - or select another
        // node and compare the same spot. A different size (another image) starts with "fit".
        PixelSize size = Source?.PixelSize ?? default;
        if (size != _imageSize)
        {
            _imageSize = size;
            ZoomToFit();
        }
        UpdateHoveredPixel();
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        if (_fitToView)
        {
            ZoomToFit();
        }
        else
        {
            ClampOffset();
            InvalidateVisual();
        }
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (!HasImageAndSize())
        {
            return;
        }
        // Ctrl (Cmd on macOS) + wheel always zooms: for a mouse, and for a Windows touchpad pinch, which the
        // system sends as exactly that.
        if (!TouchpadScrollDetector.IsZoomGesture(e) && _touchpad.IsTouchpadScroll(e))
        {
            // Two fingers on a touchpad: move the image the way a browser moves a page. Delta > 0 means
            // "scrolled up / left", so the content follows the fingers (natural scrolling is applied by the OS).
            _offsetX += e.Delta.X * ScrollStep;
            _offsetY += e.Delta.Y * ScrollStep;
            _fitToView = false;
            ClampOffset();
            ViewChanged();
        }
        else
        {
            // Delta.Y: +1 per notch away from the user; Pow also handles the fractions of a pinch smoothly.
            ZoomAround(e.GetPosition(this), _zoom * Math.Pow(WheelZoomFactor, e.Delta.Y));
        }
        e.Handled = true; // do not let a parent ScrollViewer scroll as well
    }


    /// <summary>macOS trackpad pinch: Delta is the change of scale (0.1 = 10 % bigger), around the fingers.</summary>
    private void OnTouchPadMagnify(object? sender, PointerDeltaEventArgs e)
    {
        if (!HasImageAndSize())
        {
            return;
        }
        // Avalonia puts the magnification into X (Y stays 0); taking whichever is set is a cheap safeguard.
        double magnification = e.Delta.X != 0 ? e.Delta.X : e.Delta.Y;
        ZoomAround(e.GetPosition(this), _zoom * (1 + magnification));
        e.Handled = true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        PointerPointProperties buttons = e.GetCurrentPoint(this).Properties;
        if (!HasImageAndSize()
            || !(buttons.IsLeftButtonPressed || buttons.IsMiddleButtonPressed || buttons.IsRightButtonPressed))
        {
            return;
        }

        if (e.ClickCount == 2 && buttons.IsLeftButtonPressed && PickMode != ImagePickMode.Paint)
        {
            ZoomToFit(); // not while painting: two quick dabs are two dabs
        }
        else if (buttons.IsLeftButtonPressed && PickMode == ImagePickMode.Paint)
        {
            // A stroke may start a little beside the image (to paint up to its edge); only far away it is ignored.
            PixelPoint pixel = ImageCoordinateAt(e.GetPosition(this));
            int reach = Math.Max(1, BrushRadius);
            if (pixel.X >= -reach && pixel.Y >= -reach && pixel.X < _imageSize.Width + reach && pixel.Y < _imageSize.Height + reach)
            {
                _strokePath = [pixel];
                _pickAction = (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0 ? PickAction.Remove : PickAction.Add;
                e.Pointer.Capture(this);
                InvalidateVisual();
            }
        }
        else if (buttons.IsLeftButtonPressed && PickMode != ImagePickMode.None)
        {
            // While picking, the LEFT button picks; middle and right still pan (next branch).
            // A pick starts only ON the image - a press beside it does nothing.
            if (ImagePixelAt(e.GetPosition(this), clamp: false) is { } pixel)
            {
                _pickStart = pixel;
                _pickCurrent = pixel;
                // Remembered NOW, at the press: letting go of Shift a moment before the mouse button
                // must not turn an "add" into a "replace". Meta = the Cmd key on macOS.
                _pickAction = (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0 ? PickAction.Remove
                    : (e.KeyModifiers & KeyModifiers.Shift) != 0 ? PickAction.Add
                    : PickAction.Replace;
                e.Pointer.Capture(this); // the drag may leave the control and still belongs to us
                InvalidateVisual();
            }
        }
        else
        {
            _dragStart = e.GetPosition(this);
            _dragStartOffset = (_offsetX, _offsetY);
            // Capture: all further pointer events go to this control, even when the mouse leaves it
            // during the drag - otherwise the drag would "lose" the image at the edge.
            e.Pointer.Capture(this);
            Cursor = new Cursor(StandardCursorType.SizeAll);
        }
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        Point position = e.GetPosition(this);
        _lastPointer = position;

        if (_strokePath is { } stroke)
        {
            PixelPoint pixel = ImageCoordinateAt(position);
            if (pixel != stroke[^1])
            {
                stroke.Add(pixel);
            }
            InvalidateVisual();
        }
        else if (_pickStart is not null)
        {
            // Beyond the image edge the pick sticks to the nearest edge pixel: dragging a box "to the end"
            // of the image does not need pixel-perfect aim.
            _pickCurrent = ImagePixelAt(position, clamp: true)!.Value;
            InvalidateVisual();
        }
        else if (PickMode == ImagePickMode.Paint && _dragStart is null)
        {
            InvalidateVisual(); // the brush circle follows the mouse
        }
        else if (_dragStart is { } start)
        {
            _offsetX = _dragStartOffset.X + position.X - start.X;
            _offsetY = _dragStartOffset.Y + position.Y - start.Y;
            _fitToView = false;
            ClampOffset();
            ViewChanged();
        }
        UpdateHoveredPixel();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_strokePath is { } stroke && e.InitialPressMouseButton == MouseButton.Left)
        {
            // Not kept on screen: the node's new mask follows within moments, and a stroke left drawn here would hide
            // whether it was taken. Cleared BEFORE releasing the capture, which would otherwise cancel it.
            _strokePath = null;
            e.Pointer.Capture(null);
            InvalidateVisual();
            var pick = new ImagePick(default, _pickAction, stroke);
            if (PickCommand is { } command && command.CanExecute(pick))
            {
                command.Execute(pick);
            }
        }
        else if (_pickStart is { } start && e.InitialPressMouseButton == MouseButton.Left)
        {
            PixelRect region = DraggedRegion(start);
            // Cleared BEFORE releasing the capture: releasing raises OnPointerCaptureLost, which treats a
            // pick still in progress as cancelled.
            _pickStart = null;
            e.Pointer.Capture(null);
            InvalidateVisual();

            // A rectangle needs a real drag; a plain click (1 x 1 pixel) in rectangle mode picks nothing.
            bool picked = PickMode == ImagePickMode.Point || (region.Width > 1 && region.Height > 1);
            // CanExecute first, as a Button does: the command decides whether it accepts the value now.
            var pick = new ImagePick(region, _pickAction);
            if (picked && PickCommand is { } command && command.CanExecute(pick))
            {
                command.Execute(pick);
            }
        }
        else if (_dragStart is not null)
        {
            e.Pointer.Capture(null); // also raises OnPointerCaptureLost, which ends the drag
        }
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _dragStart = null;
        if (_pickStart is not null || _strokePath is not null) // lost in the middle of a pick (another window took the mouse): cancel
        {
            _pickStart = null;
            _strokePath = null;
            InvalidateVisual();
        }
        UpdateCursor();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_dragStart is null && _pickStart is null && _strokePath is null) // during a drag the mouse may leave without "leaving"
        {
            _lastPointer = null;
            HoveredPixel = null;
            if (PickMode == ImagePickMode.Paint)
            {
                InvalidateVisual(); // no brush circle left behind at the edge
            }
        }
    }

    /// <summary>Picking shows a crosshair, the normal viewer the default arrow.</summary>
    private void UpdateCursor() =>
        Cursor = PickMode == ImagePickMode.None ? null : new Cursor(StandardCursorType.Cross);

    /// <summary>Changes the zoom so that the image point under <paramref name="anchor"/> stays under it.</summary>
    private void ZoomAround(Point anchor, double newZoom)
    {
        // You can zoom out to half of "fit" (or to 1:1 for images smaller than the view) and in to 64x.
        double minZoom = Math.Min(FitZoom() / 2, 1 / Scaling);
        newZoom = Math.Clamp(newZoom, minZoom, MaxDeviceZoom / Scaling);

        // anchor = offset + imagePoint * zoom   ->   imagePoint = (anchor - offset) / zoom
        // Keeping imagePoint fixed with the new zoom: offset' = anchor - imagePoint * zoom'
        double imageX = (anchor.X - _offsetX) / _zoom;
        double imageY = (anchor.Y - _offsetY) / _zoom;
        _zoom = newZoom;
        _offsetX = anchor.X - imageX * newZoom;
        _offsetY = anchor.Y - imageY * newZoom;
        _fitToView = false;

        ClampOffset();
        ViewChanged();
    }

    /// <summary>Keeps at least a <see cref="MinVisible"/> strip of the image inside the control.</summary>
    private void ClampOffset()
    {
        double width = _imageSize.Width * _zoom, height = _imageSize.Height * _zoom;
        double keepX = Math.Min(MinVisible, width), keepY = Math.Min(MinVisible, height);
        // Max/Min instead of Math.Clamp: Clamp throws when min > max, possible for a tiny control.
        _offsetX = Math.Max(keepX - width, Math.Min(Bounds.Width - keepX, _offsetX));
        _offsetY = Math.Max(keepY - height, Math.Min(Bounds.Height - keepY, _offsetY));
    }

    private void ViewChanged()
    {
        ZoomPercent = _zoom * Scaling * 100;
        UpdateHoveredPixel();
        InvalidateVisual(); // zoom and offset are plain fields, so Avalonia does not know it must repaint
        Link?.Publish(this, _zoom, _offsetX, _offsetY, _fitToView); // the linked viewers follow
    }

    /// <summary>Another viewer of the same <see cref="Link"/> changed its view: take it over (without publishing it again).</summary>
    internal void ApplyLinkedView(double zoom, double offsetX, double offsetY, bool fitToView)
    {
        _zoom = zoom;
        _offsetX = offsetX;
        _offsetY = offsetY;
        _fitToView = fitToView;
        ZoomPercent = _zoom * Scaling * 100;
        UpdateHoveredPixel();
        InvalidateVisual();
    }

    // The link knows only viewers that are on screen: registered when attached, removed when detached
    // (and when the Link property itself changes - see OnPropertyChanged).
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Link?.Add(this);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Link?.Remove(this);
    }

    /// <summary>
    /// The image corner rounded to whole PHYSICAL pixels. With nearest-neighbour drawing at 1:1, a corner
    /// at x = 10.4 would make some image columns one screen pixel wider than others.
    /// </summary>
    private Point SnappedCorner()
    {
        double scaling = Scaling;
        return new Point(Math.Round(_offsetX * scaling) / scaling, Math.Round(_offsetY * scaling) / scaling);
    }

    private void UpdateHoveredPixel() =>
        HoveredPixel = _lastPointer is { } position && Source is not null ? ImagePixelAt(position, clamp: false) : null;

    /// <summary>
    /// The image pixel under a point of the control. Outside the image: null - or, with
    /// <paramref name="clamp"/>, the nearest pixel on the image's edge.
    /// </summary>
    private PixelPoint? ImagePixelAt(Point position, bool clamp)
    {
        if (_imageSize.Width <= 0 || _imageSize.Height <= 0)
        {
            return null;
        }
        Point corner = SnappedCorner(); // the same corner as drawn, so the readout matches the picture
        int x = (int)Math.Floor((position.X - corner.X) / _zoom);
        int y = (int)Math.Floor((position.Y - corner.Y) / _zoom);
        if (clamp)
        {
            return new PixelPoint(Math.Clamp(x, 0, _imageSize.Width - 1), Math.Clamp(y, 0, _imageSize.Height - 1));
        }
        return x >= 0 && y >= 0 && x < _imageSize.Width && y < _imageSize.Height ? new PixelPoint(x, y) : null;
    }

    private double FitZoom() => Math.Min(Bounds.Width / _imageSize.Width, Bounds.Height / _imageSize.Height);

    private bool HasImageAndSize() =>
        _imageSize.Width > 0 && _imageSize.Height > 0 && Bounds.Width > 0 && Bounds.Height > 0;
}
