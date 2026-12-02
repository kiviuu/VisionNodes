using System.ComponentModel;
using OpenCvSharp;
using VisionNodes.Core.Algorithms;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;

namespace VisionNodes.Core.Nodes.Geometry;

/// <summary>How the pixels between the original ones are computed when an image is scaled.</summary>
public enum ResizeInterpolation
{
    [Description("Copies the nearest pixel: blocky, but keeps the exact values (label-like data, pixel art).")]
    Nearest,

    [Description("Bilinear: smooth and fast - a good default for enlarging and slight changes.")]
    Linear,

    [Description("Bicubic: sharper than Linear when enlarging, slightly slower.")]
    Cubic,

    [Description("Averages the covered pixels: the best choice for SHRINKING (no aliasing, no moire).")]
    Area,

    [Description("Lanczos (8 x 8): the sharpest, slowest; can ring slightly at hard edges.")]
    Lanczos
}

/// <summary>Interpolation for rotation and perspective (OpenCV's warps do not offer Area).</summary>
public enum WarpInterpolation
{
    [Description("Copies the nearest pixel: blocky, but keeps the exact values.")]
    Nearest,

    [Description("Bilinear: smooth and fast - the usual choice.")]
    Linear,

    [Description("Bicubic: sharper, slightly slower.")]
    Cubic,

    [Description("Lanczos (8 x 8): the sharpest, slowest.")]
    Lanczos
}

/// <summary>What fills the area outside the original image.</summary>
public enum BorderFill
{
    [Description("Black (0).")]
    Black,

    [Description("White (255).")]
    White,

    [Description("Repeats the edge pixels outwards: aaaa|abcd|dddd.")]
    Replicate,

    [Description("Mirrors the image at its edge: dcb|abcd|cba.")]
    Reflect,

    [Description("Continues with the opposite side, as if the image were tiled: bcd|abcd|abc. Pad only.")]
    Wrap
}

/// <summary>Shared by the geometry nodes: OpenCV codes, and the rule that a mask stays a mask.</summary>
internal static class GeometryOps
{
    public static InterpolationFlags Flag(ResizeInterpolation mode) => mode switch
    {
        ResizeInterpolation.Nearest => InterpolationFlags.Nearest,
        ResizeInterpolation.Linear => InterpolationFlags.Linear,
        ResizeInterpolation.Cubic => InterpolationFlags.Cubic,
        ResizeInterpolation.Area => InterpolationFlags.Area,
        _ => InterpolationFlags.Lanczos4
    };

    public static InterpolationFlags Flag(WarpInterpolation mode) => mode switch
    {
        WarpInterpolation.Nearest => InterpolationFlags.Nearest,
        WarpInterpolation.Linear => InterpolationFlags.Linear,
        WarpInterpolation.Cubic => InterpolationFlags.Cubic,
        _ => InterpolationFlags.Lanczos4
    };

    public static (BorderTypes Type, Scalar Value) Border(BorderFill fill) => fill switch
    {
        BorderFill.Black => (BorderTypes.Constant, Scalar.All(0)),
        BorderFill.White => (BorderTypes.Constant, Scalar.All(255)),
        BorderFill.Replicate => (BorderTypes.Replicate, Scalar.All(0)),
        BorderFill.Reflect => (BorderTypes.Reflect101, Scalar.All(0)),
        _ => (BorderTypes.Wrap, Scalar.All(0))
    };

    /// <summary>
    /// A mask: one channel with nothing but 0 and 255. Scaling or rotating it with interpolation creates in-between
    /// values at the edges - <see cref="KeepMask"/> thresholds them back, so a mask stays a mask (0 / 255) and can go
    /// on into every node that wants a mask.
    /// </summary>
    public static bool IsMask(Mat image)
    {
        if (image.Channels() != 1 || image.Depth() != MatType.CV_8U)
        {
            return false;
        }
        using var between = new Mat();
        Cv2.InRange(image, Scalar.All(1), Scalar.All(254), between);
        return Cv2.CountNonZero(between) == 0;
    }

    /// <summary>Thresholds an interpolated mask back to 0 / 255 (in place): above the middle (127) = object.</summary>
    public static void KeepMask(Mat result) => Cv2.Threshold(result, result, 127, 255, ThresholdTypes.Binary);
}

[Node("geometry.crop", "Crop", Category = "Geometry",
    Description = "Cuts a rectangle out of the image - draw it on the preview (Pick).")]
[PickOnImage(nameof(X), nameof(Y), nameof(Width), nameof(Height))]
public sealed class CropNode : Node
{
    public const string InputPort = "in";
    public const string OutputPort = "out";

    public CropNode()
    {
        AddInput(InputPort, "Image", PortType.Image);
        AddOutput(OutputPort, "Cropped", PortType.BinaryMask, typeFrom: [InputPort]);
    }

    [Param("X", Min = 0, Description = "Left edge of the rectangle (pixels). Draw the rectangle on the preview with Pick.")]
    public int X { get => _x; set => SetParameter(ref _x, value); }
    private int _x;

    [Param("Y", Min = 0, Description = "Top edge of the rectangle (pixels).")]
    public int Y { get => _y; set => SetParameter(ref _y, value); }
    private int _y;

    [Param("Width", Min = 0, Description = "0 = up to the right edge of the image.")]
    public int Width { get => _width; set => SetParameter(ref _width, value); }
    private int _width;

    [Param("Height", Min = 0, Description = "0 = down to the bottom edge of the image.")]
    public int Height { get => _height; set => SetParameter(ref _height, value); }
    private int _height;

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        Mat image = inputs.GetImage(InputPort);
        // Width / height 0 = to the edge; the rectangle is clipped to the image.
        int x = Math.Max(0, X), y = Math.Max(0, Y);
        int right = Width > 0 ? Math.Min(image.Width, X + Width) : image.Width;
        int bottom = Height > 0 ? Math.Min(image.Height, Y + Height) : image.Height;
        if (right <= x || bottom <= y)
        {
            throw new InvalidOperationException(
                $"The rectangle ({X}, {Y}, {Width} x {Height}) lies outside the image ({image.Width} x {image.Height}).");
        }
        using var region = new Mat(image, new Rect(x, y, right - x, bottom - y)); // a view into the input...
        region.CopyTo(outputs.CreateImage(OutputPort));                          // ...copied: the output owns its pixels
    }
}

public enum ResizeMode
{
    [Description("Multiply both sides by Scale.")]
    Scale,

    [Description("Exactly Width x Height - stretches when the proportions differ.")]
    ExactSize,

    [Description("As large as possible inside Width x Height, proportions kept (e.g. longest side 640: 640 x 640).")]
    FitInside
}

[Node("geometry.resize", "Resize", Category = "Geometry",
    Description = "Scales the image: by a factor, to an exact size, or to fit inside a size keeping its proportions. A mask stays a mask.")]
public sealed class ResizeNode : Node
{
    public const string InputPort = "in";
    public const string OutputPort = "out";

    public ResizeNode()
    {
        AddInput(InputPort, "Image", PortType.Image);
        AddOutput(OutputPort, "Resized", PortType.BinaryMask, typeFrom: [InputPort]);
    }

    [Param("Mode")]
    public ResizeMode Mode { get => _mode; set => SetParameter(ref _mode, value); }
    private ResizeMode _mode = ResizeMode.Scale;

    [Param("Scale", Min = 0.05, Max = 10, Logarithmic = true, Description = "Mode Scale: 0.5 = half, 2 = double.")]
    public double Scale { get => _scale; set => SetParameter(ref _scale, value); }
    private double _scale = 0.5;

    [Param("Width", Min = 1, Max = 10000, Description = "Modes Exact size and Fit inside (pixels).")]
    public int Width { get => _width; set => SetParameter(ref _width, value); }
    private int _width = 640;

    [Param("Height", Min = 1, Max = 10000, Description = "Modes Exact size and Fit inside (pixels).")]
    public int Height { get => _height; set => SetParameter(ref _height, value); }
    private int _height = 640;

    [Param("Interpolation", Description = "Area is best for shrinking, Linear / Cubic for enlarging.")]
    public ResizeInterpolation Interpolation { get => _interpolation; set => SetParameter(ref _interpolation, value); }
    private ResizeInterpolation _interpolation = ResizeInterpolation.Area;

    /// <summary>The size the image gets (shared with the Python export, which writes it out as it is computed here).</summary>
    internal (int Width, int Height) TargetSize(int width, int height)
    {
        double scale = Mode switch
        {
            ResizeMode.Scale => Scale,
            ResizeMode.FitInside => Math.Min((double)Width / width, (double)Height / height),
            _ => double.NaN
        };
        return Mode == ResizeMode.ExactSize
            ? (Width, Height)
            : (Math.Max(1, (int)Math.Round(width * scale)), Math.Max(1, (int)Math.Round(height * scale)));
    }

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        if (!(Scale > 0) || Width < 1 || Height < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(Scale), "Scale, Width and Height must be greater than 0.");
        }
        Mat image = inputs.GetImage(InputPort);
        (int width, int height) = TargetSize(image.Width, image.Height);
        Mat result = outputs.CreateImage(OutputPort);
        Cv2.Resize(image, result, new Size(width, height), 0, 0, GeometryOps.Flag(Interpolation));
        if (GeometryOps.IsMask(image))
        {
            GeometryOps.KeepMask(result);
        }
    }
}

public enum FlipOperation
{
    [Description("Mirror left <-> right.")]
    FlipHorizontal,

    [Description("Mirror top <-> bottom.")]
    FlipVertical,

    [Description("Turn 90 degrees clockwise (width and height swap).")]
    Rotate90Clockwise,

    [Description("Turn 180 degrees (= both flips).")]
    Rotate180,

    [Description("Turn 90 degrees counter-clockwise (width and height swap).")]
    Rotate90CounterClockwise,

    [Description("Swap rows and columns (mirror at the main diagonal).")]
    Transpose
}

[Node("geometry.flip", "Flip / rotate 90", Category = "Geometry",
    Description = "Mirrors the image or turns it by 90 / 180 degrees - exactly, without interpolation (data augmentation).")]
public sealed class FlipNode : Node
{
    public const string InputPort = "in";
    public const string OutputPort = "out";

    public FlipNode()
    {
        AddInput(InputPort, "Image", PortType.Image);
        AddOutput(OutputPort, "Result", PortType.BinaryMask, typeFrom: [InputPort]);
    }

    [Param("Operation")]
    public FlipOperation Operation { get => _operation; set => SetParameter(ref _operation, value); }
    private FlipOperation _operation = FlipOperation.FlipHorizontal;

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        Mat image = inputs.GetImage(InputPort);
        Mat result = outputs.CreateImage(OutputPort);
        switch (Operation)
        {
            case FlipOperation.FlipHorizontal:
                Cv2.Flip(image, result, FlipMode.Y);
                break;
            case FlipOperation.FlipVertical:
                Cv2.Flip(image, result, FlipMode.X);
                break;
            case FlipOperation.Rotate90Clockwise:
                Cv2.Rotate(image, result, RotateFlags.Rotate90Clockwise);
                break;
            case FlipOperation.Rotate180:
                Cv2.Rotate(image, result, RotateFlags.Rotate180);
                break;
            case FlipOperation.Rotate90CounterClockwise:
                Cv2.Rotate(image, result, RotateFlags.Rotate90Counterclockwise);
                break;
            default:
                Cv2.Transpose(image, result);
                break;
        }
    }
}

[Node("geometry.rotate", "Rotate", Category = "Geometry",
    Description = "Turns the image by any angle around its centre - the corners cut off, or the canvas enlarged to keep them. A mask stays a mask.")]
public sealed class RotateNode : Node
{
    public const string InputPort = "in";
    public const string OutputPort = "out";

    public RotateNode()
    {
        AddInput(InputPort, "Image", PortType.Image);
        AddOutput(OutputPort, "Rotated", PortType.BinaryMask, typeFrom: [InputPort]);
    }

    [Param("Angle", Min = -180, Max = 180, Description = "Degrees, counter-clockwise (negative = clockwise).")]
    public double Angle { get => _angle; set => SetParameter(ref _angle, value); }
    private double _angle = 15;

    [Param("Enlarge", Description = "Make the canvas big enough for the whole turned image (otherwise the size stays and the corners are cut off).")]
    public bool Enlarge { get => _enlarge; set => SetParameter(ref _enlarge, value); }
    private bool _enlarge;

    [Param("Interpolation")]
    public WarpInterpolation Interpolation { get => _interpolation; set => SetParameter(ref _interpolation, value); }
    private WarpInterpolation _interpolation = WarpInterpolation.Linear;

    [Param("Background", Description = "What fills the corners that come from outside the image (Wrap is like Reflect here).")]
    public BorderFill Background { get => _background; set => SetParameter(ref _background, value); }
    private BorderFill _background = BorderFill.Black;

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        Mat image = inputs.GetImage(InputPort);
        int width = image.Width, height = image.Height;
        var centre = new Point2f(width / 2f, height / 2f);
        using Mat matrix = Cv2.GetRotationMatrix2D(centre, Angle, 1.0);
        if (Enlarge)
        {
            // The turned image's bounding box, and the matrix shifted so that its centre is the new canvas's centre.
            double cos = Math.Abs(matrix.At<double>(0, 0)), sin = Math.Abs(matrix.At<double>(0, 1));
            int newWidth = (int)Math.Round(height * sin + width * cos), newHeight = (int)Math.Round(height * cos + width * sin);
            matrix.Set(0, 2, matrix.At<double>(0, 2) + newWidth / 2.0 - centre.X);
            matrix.Set(1, 2, matrix.At<double>(1, 2) + newHeight / 2.0 - centre.Y);
            (width, height) = (newWidth, newHeight);
        }
        (BorderTypes border, Scalar value) = GeometryOps.Border(Background == BorderFill.Wrap ? BorderFill.Reflect : Background);
        Mat result = outputs.CreateImage(OutputPort);
        Cv2.WarpAffine(image, result, matrix, new Size(width, height), GeometryOps.Flag(Interpolation), border, value);
        if (GeometryOps.IsMask(image))
        {
            GeometryOps.KeepMask(result);
        }
    }
}

public enum PadMode
{
    [Description("Top, Bottom, Left and Right pixels.")]
    Margins,

    [Description("The shorter side is padded (on both ends) until the image is square - e.g. before resizing for a network.")]
    Square,

    [Description("Padded (centred) to at least Width x Height; a larger side stays as it is.")]
    ToSize
}

[Node("geometry.pad", "Pad", Category = "Geometry",
    Description = "Adds a border around the image: given margins, up to a square, or up to a size. A mask stays a mask with Black / White.")]
public sealed class PadNode : Node
{
    public const string InputPort = "in";
    public const string OutputPort = "out";

    public PadNode()
    {
        AddInput(InputPort, "Image", PortType.Image);
        AddOutput(OutputPort, "Padded", PortType.BinaryMask, typeFrom: [InputPort]);
    }

    [Param("Mode")]
    public PadMode Mode { get => _mode; set => SetParameter(ref _mode, value); }
    private PadMode _mode = PadMode.Margins;

    [Param("Top", Min = 0, Max = 2000)]
    public int Top { get => _top; set => SetParameter(ref _top, value); }
    private int _top = 10;

    [Param("Bottom", Min = 0, Max = 2000)]
    public int Bottom { get => _bottom; set => SetParameter(ref _bottom, value); }
    private int _bottom = 10;

    [Param("Left", Min = 0, Max = 2000)]
    public int Left { get => _left; set => SetParameter(ref _left, value); }
    private int _left = 10;

    [Param("Right", Min = 0, Max = 2000)]
    public int Right { get => _right; set => SetParameter(ref _right, value); }
    private int _right = 10;

    [Param("Width", Min = 1, Max = 10000, Description = "Mode To size.")]
    public int Width { get => _width; set => SetParameter(ref _width, value); }
    private int _width = 640;

    [Param("Height", Min = 1, Max = 10000, Description = "Mode To size.")]
    public int Height { get => _height; set => SetParameter(ref _height, value); }
    private int _height = 640;

    [Param("Fill")]
    public BorderFill Fill { get => _fill; set => SetParameter(ref _fill, value); }
    private BorderFill _fill = BorderFill.Black;

    /// <summary>The four margins for an image of this size (shared with the Python export).</summary>
    internal (int Top, int Bottom, int Left, int Right) Margins(int width, int height)
    {
        static (int Before, int After) Centre(int missing) => (missing / 2, missing - missing / 2);
        switch (Mode)
        {
            case PadMode.Square:
            {
                (int top, int bottom) = Centre(Math.Max(0, width - height));
                (int left, int right) = Centre(Math.Max(0, height - width));
                return (top, bottom, left, right);
            }
            case PadMode.ToSize:
            {
                (int top, int bottom) = Centre(Math.Max(0, Height - height));
                (int left, int right) = Centre(Math.Max(0, Width - width));
                return (top, bottom, left, right);
            }
            default:
                return (Math.Max(0, Top), Math.Max(0, Bottom), Math.Max(0, Left), Math.Max(0, Right));
        }
    }

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        Mat image = inputs.GetImage(InputPort);
        (int top, int bottom, int left, int right) = Margins(image.Width, image.Height);
        (BorderTypes border, Scalar value) = GeometryOps.Border(Fill);
        Cv2.CopyMakeBorder(image, outputs.CreateImage(OutputPort), top, bottom, left, right, border, value);
    }
}

[Node("geometry.perspective", "Perspective", Category = "Geometry",
    Description = "Straightens a skewed quadrilateral (a sheet, a screen, a sign) into a rectangle - click its 4 corners on the preview (Pick).")]
[PickOnImage(nameof(Corners))]
public sealed class PerspectiveNode : Node
{
    public const string InputPort = "in";
    public const string OutputPort = "out";

    public PerspectiveNode()
    {
        AddInput(InputPort, "Image", PortType.Image);
        AddOutput(OutputPort, "Straightened", PortType.BinaryMask, typeFrom: [InputPort]);
    }

    [Param("Corners", Description = "The 4 corners 'x,y' separated by ';' - on the preview (Pick): click the first, Shift + click the other three, in any order.")]
    public string Corners { get => _corners; set => SetParameter(ref _corners, value); }
    private string _corners = "";

    [Param("Width", Min = 0, Max = 10000, Description = "Size of the result; 0 = from the corners (the longer of the two opposite sides).")]
    public int Width { get => _width; set => SetParameter(ref _width, value); }
    private int _width;

    [Param("Height", Min = 0, Max = 10000, Description = "0 = from the corners.")]
    public int Height { get => _height; set => SetParameter(ref _height, value); }
    private int _height;

    [Param("Interpolation")]
    public WarpInterpolation Interpolation { get => _interpolation; set => SetParameter(ref _interpolation, value); }
    private WarpInterpolation _interpolation = WarpInterpolation.Linear;

    /// <summary>
    /// The 4 corners in the order top-left, top-right, bottom-right, bottom-left - whatever order they were clicked in:
    /// top-left has the smallest x + y, bottom-right the largest, top-right the smallest y - x, bottom-left the largest.
    /// </summary>
    internal static (int X, int Y)[] Ordered(IReadOnlyList<(int X, int Y)> corners) =>
    [
        corners.MinBy(p => p.X + p.Y), corners.MinBy(p => p.Y - p.X),
        corners.MaxBy(p => p.X + p.Y), corners.MaxBy(p => p.Y - p.X)
    ];

    /// <summary>The result's size: the given one, or the longer of each pair of opposite sides (shared with Python).</summary>
    internal (int Width, int Height) TargetSize((int X, int Y)[] c)
    {
        static double Distance((int X, int Y) a, (int X, int Y) b) =>
            Math.Sqrt((double)(a.X - b.X) * (a.X - b.X) + (double)(a.Y - b.Y) * (a.Y - b.Y));
        int width = Width > 0 ? Width : Math.Max(1, (int)Math.Round(Math.Max(Distance(c[0], c[1]), Distance(c[3], c[2]))));
        int height = Height > 0 ? Height : Math.Max(1, (int)Math.Round(Math.Max(Distance(c[0], c[3]), Distance(c[1], c[2]))));
        return (width, height);
    }

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        List<(int X, int Y)> picked = PointListText.Parse(Corners, "Corners");
        if (picked.Count != 4)
        {
            throw new InvalidOperationException(
                $"Pick the 4 corners on the preview (Pick) - {picked.Count} given. Click the first, Shift + click the others.");
        }
        (int X, int Y)[] c = Ordered(picked);
        (int width, int height) = TargetSize(c);
        Point2f[] from = c.Select(p => new Point2f(p.X, p.Y)).ToArray();
        Point2f[] to = [new(0, 0), new(width - 1, 0), new(width - 1, height - 1), new(0, height - 1)];
        using Mat matrix = Cv2.GetPerspectiveTransform(from, to);
        Mat image = inputs.GetImage(InputPort);
        Mat result = outputs.CreateImage(OutputPort);
        Cv2.WarpPerspective(image, result, matrix, new Size(width, height), GeometryOps.Flag(Interpolation),
            BorderTypes.Constant, Scalar.All(0));
        if (GeometryOps.IsMask(image))
        {
            GeometryOps.KeepMask(result);
        }
    }
}
