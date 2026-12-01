using OpenCvSharp;
using VisionNodes.Core.Algorithms;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;

namespace VisionNodes.Core.Nodes.Analysis;

/// <summary>What is drawn for every object of the mask (each one is a different OpenCV shape function).</summary>
public enum ContourShape
{
    /// <summary>The outline itself (findContours + drawContours).</summary>
    Contour,

    /// <summary>The smallest CONVEX polygon containing the object - like a rubber band around it (convexHull).</summary>
    ConvexHull,

    /// <summary>The outline simplified to a few corners (approxPolyDP, Douglas-Peucker), see Precision.</summary>
    Polygon,

    /// <summary>Axis-aligned bounding rectangle (boundingRect).</summary>
    BoundingBox,

    /// <summary>The smallest rectangle at any angle (minAreaRect): shows the object's orientation.</summary>
    RotatedBox,

    /// <summary>The smallest circle containing the object (minEnclosingCircle).</summary>
    EnclosingCircle,

    /// <summary>The ellipse fitted to the outline by least squares (fitEllipse).</summary>
    Ellipse
}

/// <summary>Colour of the drawn shapes.</summary>
public enum OverlayColor
{
    /// <summary>Every object its own colour (the same palette as "Colorize labels").</summary>
    PerObject,
    Red,
    Green,
    Blue,
    Yellow,
    White
}

[Node("analysis.contours", "Contours", Category = "Analysis",
    Description = "Draws the outline - or the hull, box, circle, ellipse... - of every object of the mask over the image.")]
public sealed class ContoursNode : Node
{
    public const string ImagePort = "image";
    public const string MaskPort = "mask";
    public const string OutputPort = "out";

    public ContoursNode()
    {
        AddInput(ImagePort, "Image", PortType.Image);
        AddInput(MaskPort, "Mask", PortType.BinaryMask);
        AddOutput(OutputPort, "Overlay", PortType.Image);
    }

    [Param("Shape")]
    public ContourShape Shape
    {
        get => _shape;
        set => SetParameter(ref _shape, value);
    }
    private ContourShape _shape = ContourShape.Contour;

    [Param("Color")]
    public OverlayColor Color
    {
        get => _color;
        set => SetParameter(ref _color, value);
    }
    private OverlayColor _color = OverlayColor.PerObject;

    [Param("Thickness", Min = 1, Max = 10, Description = "Line width in pixels.")]
    public int Thickness
    {
        get => _thickness;
        set => SetParameter(ref _thickness, value);
    }
    private int _thickness = 2;

    [Param("Holes", Description = "Shape = Contour: also draw the outlines of holes inside the objects.")]
    public bool Holes
    {
        get => _holes;
        set => SetParameter(ref _holes, value);
    }
    private bool _holes;

    [Param("Precision", Min = 0.1, Max = 20, Logarithmic = true,
        Description = "Shape = Polygon: allowed deviation from the outline, in % of its length. Bigger = fewer corners.")]
    public double Precision
    {
        get => _precision;
        set => SetParameter(ref _precision, value);
    }
    private double _precision = 2;

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        ContourShape shape = Shape;
        OverlayColor color = Color;
        int thickness = Thickness;
        double precision = Precision;
        ArgumentOutOfRangeException.ThrowIfLessThan(thickness, 1, nameof(Thickness));
        if (!(precision > 0))
        {
            throw new ArgumentOutOfRangeException(nameof(Precision), precision, "Precision must be greater than 0.");
        }

        Mat image = inputs.GetImage(ImagePort);
        Mat mask = inputs.GetImage(MaskPort);
        InputMatching.RequireSameSize(image, "Image", mask, "Mask");

        // Draw on a colour copy of the image (a gray image is converted, so coloured lines are possible).
        Mat result = outputs.CreateImage(OutputPort);
        Mat background = InputMatching.WithChannels(image, 3, out Mat? converted);
        using (converted)
        {
            background.CopyTo(result);
        }

        // External = outer outlines only. CComp = outer outlines AND hole outlines, in a two-level hierarchy:
        // hierarchy[i].Parent is -1 for an outer outline and the index of its object's outline for a hole.
        // ApproxNone keeps every boundary pixel: fitEllipse needs at least 5 points, which a rectangle
        // stored as 4 corners (ApproxSimple) would not have.
        bool withHoles = Holes && shape == ContourShape.Contour;
        Cv2.FindContours(mask, out Point[][] contours, out HierarchyIndex[] hierarchy,
            withHoles ? RetrievalModes.CComp : RetrievalModes.External, ContourApproximationModes.ApproxNone);

        // Object number of every outline (holes get the number of their object -> the same colour).
        var objectNumber = new int[contours.Length];
        int objects = 0;
        for (int i = 0; i < contours.Length; i++)
        {
            if (hierarchy[i].Parent < 0)
            {
                objectNumber[i] = ++objects;
            }
        }

        for (int i = 0; i < contours.Length; i++)
        {
            bool isHole = hierarchy[i].Parent >= 0;
            int number = isHole ? objectNumber[hierarchy[i].Parent] : objectNumber[i];
            Draw(result, contours, i, shape, ColourOf(color, number), thickness, precision);
        }
    }

    private static void Draw(Mat target, Point[][] contours, int index, ContourShape shape, Scalar colour,
        int thickness, double precision)
    {
        Point[] contour = contours[index];
        // Two line styles:
        // - Exact (8-connected): full-colour pixels exactly where the outline is. For shapes that lie on
        //   the pixel grid anyway - the contour (a chain of boundary pixels) and the axis-aligned box.
        // - Smooth (anti-aliased): edge pixels partly blended with the image. Looks better for slanted and
        //   curved shapes, but a 1-pixel line is never at full intensity, so not for the exact ones.
        const LineTypes Exact = LineTypes.Link8;
        const LineTypes Smooth = LineTypes.AntiAlias;

        switch (shape)
        {
            case ContourShape.Contour:
                Cv2.DrawContours(target, contours, index, colour, thickness, Exact);
                break;

            case ContourShape.ConvexHull:
                Cv2.Polylines(target, [Cv2.ConvexHull(contour)], isClosed: true, colour, thickness, Smooth);
                break;

            case ContourShape.Polygon:
                // epsilon = the largest allowed distance between the outline and the simplified polygon.
                double epsilon = precision / 100 * Cv2.ArcLength(contour, closed: true);
                Cv2.Polylines(target, [Cv2.ApproxPolyDP(contour, epsilon, closed: true)], isClosed: true, colour,
                    thickness, Smooth);
                break;

            case ContourShape.BoundingBox:
                Cv2.Rectangle(target, Cv2.BoundingRect(contour), colour, thickness, Exact);
                break;

            case ContourShape.RotatedBox:
                Point[] corners = Cv2.MinAreaRect(contour).Points().Select(ToPoint).ToArray();
                Cv2.Polylines(target, [corners], isClosed: true, colour, thickness, Smooth);
                break;

            case ContourShape.EnclosingCircle:
                Cv2.MinEnclosingCircle(contour, out Point2f centre, out float radius);
                Cv2.Circle(target, ToPoint(centre), (int)Math.Round(radius), colour, thickness, Smooth);
                break;

            case ContourShape.Ellipse:
                RotatedRect ellipse = contour.Length >= 5 ? Cv2.FitEllipse(contour) : default;
                // Too few points, or a degenerate fit (all points on a line): draw the outline instead.
                if (ellipse.Size.Width > 0 && ellipse.Size.Height > 0 &&
                    float.IsFinite(ellipse.Size.Width) && float.IsFinite(ellipse.Size.Height))
                {
                    Cv2.Ellipse(target, ellipse, colour, thickness, Smooth);
                }
                else
                {
                    Cv2.DrawContours(target, contours, index, colour, thickness, Exact);
                }
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(shape), shape, null);
        }
    }

    private static Point ToPoint(Point2f point) => new((int)Math.Round(point.X), (int)Math.Round(point.Y));

    // Colours as Scalar in OpenCV's order: (blue, green, red).
    private static Scalar ColourOf(OverlayColor color, int objectNumber) => color switch
    {
        OverlayColor.PerObject => ToScalar(LabelColors.ColorOf(objectNumber)),
        OverlayColor.Red => new Scalar(0, 0, 255),
        OverlayColor.Green => new Scalar(0, 255, 0),
        OverlayColor.Blue => new Scalar(255, 0, 0),
        OverlayColor.Yellow => new Scalar(0, 255, 255),
        OverlayColor.White => new Scalar(255, 255, 255),
        _ => throw new ArgumentOutOfRangeException(nameof(color), color, null)
    };

    private static Scalar ToScalar(Vec3b bgr) => new(bgr.Item0, bgr.Item1, bgr.Item2);
}
