using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace VisionNodes.App.Controls;

/// <summary>
/// Shows a bitmap that can be zoomed (mouse wheel, around the cursor) and panned (drag with the left or
/// middle button), and reports which image pixel is under the mouse. Double-click = fit to the view.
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
/// in the app depends on it. Only the result that matters to the app - the hovered pixel - goes out,
/// through <see cref="HoveredPixel"/>.
/// </para>
/// </remarks>
public sealed class ImageViewer : Control
{
    private const double WheelZoomFactor = 1.25; // one wheel notch
    private const double MaxDeviceZoom = 64;     // one image pixel = at most 64 x 64 screen pixels
    private const double MinVisible = 32;        // panning never pushes the image completely out of view

    public static readonly StyledProperty<Bitmap?> SourceProperty =
        AvaloniaProperty.Register<ImageViewer, Bitmap?>(nameof(Source));

    /// <summary>
    /// "AddOwner": reuse Panel's Background property (same name, type, default) instead of declaring a new
    /// one. A background also makes the whole area hit-testable: without anything drawn under the mouse,
    /// a control receives no pointer events there.
    /// </summary>
    public static readonly StyledProperty<IBrush?> BackgroundProperty =
        Panel.BackgroundProperty.AddOwner<ImageViewer>();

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

    static ImageViewer()
    {
        AffectsRender<ImageViewer>(SourceProperty, BackgroundProperty);
    }

    public ImageViewer()
    {
        ClipToBounds = true; // a zoomed-in image must not draw over the neighbouring panels
    }

    public Bitmap? Source
    {
        get => GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    public IBrush? Background
    {
        get => GetValue(BackgroundProperty);
        set => SetValue(BackgroundProperty, value);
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
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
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
        // Delta.Y: +1 per notch away from the user. Touchpads send fractions; Pow handles both smoothly.
        ZoomAround(e.GetPosition(this), _zoom * Math.Pow(WheelZoomFactor, e.Delta.Y));
        e.Handled = true; // do not let a parent ScrollViewer scroll as well
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        PointerPointProperties buttons = e.GetCurrentPoint(this).Properties;
        if (!HasImageAndSize() || !(buttons.IsLeftButtonPressed || buttons.IsMiddleButtonPressed))
        {
            return;
        }

        if (e.ClickCount == 2 && buttons.IsLeftButtonPressed)
        {
            ZoomToFit();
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

        if (_dragStart is { } start)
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
        if (_dragStart is not null)
        {
            e.Pointer.Capture(null); // also raises OnPointerCaptureLost, which ends the drag
        }
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _dragStart = null;
        Cursor = null;
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_dragStart is null) // while dragging the mouse may leave the control without "leaving" the image
        {
            _lastPointer = null;
            HoveredPixel = null;
        }
    }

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

    private void UpdateHoveredPixel()
    {
        PixelPoint? pixel = null;
        if (_lastPointer is { } position && Source is not null)
        {
            Point corner = SnappedCorner(); // the same corner as drawn, so the readout matches the picture
            int x = (int)Math.Floor((position.X - corner.X) / _zoom);
            int y = (int)Math.Floor((position.Y - corner.Y) / _zoom);
            if (x >= 0 && y >= 0 && x < _imageSize.Width && y < _imageSize.Height)
            {
                pixel = new PixelPoint(x, y);
            }
        }
        HoveredPixel = pixel;
    }

    private double FitZoom() => Math.Min(Bounds.Width / _imageSize.Width, Bounds.Height / _imageSize.Height);

    private bool HasImageAndSize() =>
        _imageSize.Width > 0 && _imageSize.Height > 0 && Bounds.Width > 0 && Bounds.Height > 0;
}
