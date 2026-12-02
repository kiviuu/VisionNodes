using System;
using Avalonia;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using VisionNodes.App.Imaging;
using VisionNodes.Core.Model;
using Mat = OpenCvSharp.Mat;

namespace VisionNodes.App.ViewModels;

/// <summary>How the comparison window shows A and B.</summary>
public enum CompareMode
{
    SideBySide,
    Wipe,
    Difference
}

/// <summary>
/// One comparison window: the two inputs of a Compare node, live. The editor refreshes it after every
/// evaluation (<see cref="Update"/>); the window only shows it.
/// </summary>
/// <remarks>
/// The node is identified by its ID, not by its NodeViewModel: undo / redo rebuild all node ViewModels, but
/// the ids stay - so an open window keeps working after Ctrl+Z.
/// </remarks>
public sealed partial class CompareViewModel : ViewModelBase, IDisposable
{
    // Full-resolution copies of A and B (owned): for the pixel values under the mouse.
    private Mat? _imageA, _imageB;
    private PortType? _typeA, _typeB;

    public CompareViewModel(Guid nodeId, string title)
    {
        NodeId = nodeId;
        Title = title;
    }

    public Guid NodeId { get; }

    /// <summary>Raised when the window has been closed; the editor then forgets and disposes this.</summary>
    public event EventHandler? Closed;

    [ObservableProperty]
    public partial string Title { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSideBySide), nameof(IsWipe), nameof(IsDifference))]
    public partial CompareMode Mode { get; set; } = CompareMode.SideBySide;

    // One bool per mode, for RadioButtons (IsChecked two-way) and for IsVisible - no converter needed.
    public bool IsSideBySide
    {
        get => Mode == CompareMode.SideBySide;
        set { if (value) Mode = CompareMode.SideBySide; }
    }

    public bool IsWipe
    {
        get => Mode == CompareMode.Wipe;
        set { if (value) Mode = CompareMode.Wipe; }
    }

    public bool IsDifference
    {
        get => Mode == CompareMode.Difference;
        set { if (value) Mode = CompareMode.Difference; }
    }

    [ObservableProperty]
    public partial Bitmap? ImageA { get; set; }

    [ObservableProperty]
    public partial Bitmap? ImageB { get; set; }

    [ObservableProperty]
    public partial Bitmap? DifferenceMap { get; set; }

    /// <summary>Wipe mode: where the split is, 0 = all B ... 1 = all A.</summary>
    [ObservableProperty]
    public partial double WipePosition { get; set; } = 0.5;

    /// <summary>"PSNR 31.2 dB · SSIM 0.9412 · ..." from the node's outputs.</summary>
    [ObservableProperty]
    public partial string Metrics { get; set; } = "";

    /// <summary>What is missing or wrong (inputs not connected, sizes differ, node deleted); empty when all is well.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    public partial string Message { get; set; } = "";

    public bool HasMessage => Message.Length > 0;

    /// <summary>Difference mode: what the brightest colour means.</summary>
    [ObservableProperty]
    public partial string DifferenceLegend { get; set; } = "";

    /// <summary>The pin: above ALL windows (Window.Topmost), not only above VisionNodes.</summary>
    [ObservableProperty]
    public partial bool IsPinned { get; set; }

    /// <summary>Image pixel under the mouse in any of the window's viewers (ImageViewer, OneWayToSource).</summary>
    [ObservableProperty]
    public partial PixelPoint? HoveredPixel { get; set; }

    [ObservableProperty]
    public partial string PixelInfo { get; set; } = "";

    /// <summary>
    /// New content after an evaluation. Takes ownership of the Mats and bitmaps (the previous ones are disposed).
    /// </summary>
    public void Update(Mat? imageA, PortType? typeA, Mat? imageB, PortType? typeB,
        Bitmap? bitmapA, Bitmap? bitmapB, Bitmap? differenceMap, double largestDifference, string metrics, string message)
    {
        Replace(ref _imageA, imageA);
        Replace(ref _imageB, imageB);
        _typeA = typeA;
        _typeB = typeB;
        ImageA = bitmapA;          // the OnChanged methods below dispose the replaced bitmaps
        ImageB = bitmapB;
        DifferenceMap = differenceMap;
        DifferenceLegend = differenceMap is null
            ? ""
            : largestDifference == 0
                ? "No difference at all."
                : $"Black = equal ... bright yellow = the largest difference: {largestDifference:0} gray levels.";
        Metrics = metrics;
        Message = message;
        UpdatePixelInfo();
    }

    public void NotifyClosed() => Closed?.Invoke(this, EventArgs.Empty);

    partial void OnImageAChanged(Bitmap? oldValue, Bitmap? newValue) => oldValue?.Dispose();

    partial void OnImageBChanged(Bitmap? oldValue, Bitmap? newValue) => oldValue?.Dispose();

    partial void OnDifferenceMapChanged(Bitmap? oldValue, Bitmap? newValue) => oldValue?.Dispose();

    partial void OnHoveredPixelChanged(PixelPoint? value) => UpdatePixelInfo();

    private void UpdatePixelInfo()
    {
        if (HoveredPixel is not { } p)
        {
            PixelInfo = "";
            return;
        }
        PixelInfo = $"x {p.X}, y {p.Y}:   A {Describe(_imageA, _typeA, p)}   ·   B {Describe(_imageB, _typeB, p)}";
    }

    private static string Describe(Mat? image, PortType? type, PixelPoint p) =>
        image is not null && p.X < image.Width && p.Y < image.Height ? PixelInspector.Describe(image, p.X, p.Y, type) : "-";

    private static void Replace(ref Mat? field, Mat? value)
    {
        Mat? previous = field;
        field = value;
        if (!ReferenceEquals(previous, value))
        {
            previous?.Dispose();
        }
    }

    public void Dispose()
    {
        ImageA = null;
        ImageB = null;
        DifferenceMap = null;
        Replace(ref _imageA, null);
        Replace(ref _imageB, null);
    }
}
