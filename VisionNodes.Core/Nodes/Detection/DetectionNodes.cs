using System.ComponentModel;
using OpenCvSharp;
using VisionNodes.Core.Algorithms;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;

namespace VisionNodes.Core.Nodes.Detection;

/// <summary>Shared code of the detection nodes: a colour canvas to draw on and the result table.</summary>
internal static class Detections
{
    /// <summary>Copies the image into <paramref name="canvas"/> as BGR, so coloured marks can be drawn on it.</summary>
    public static void Canvas(Mat image, Mat canvas)
    {
        Mat bgr = InputMatching.WithChannels(image, 3, out Mat? converted);
        using (converted)
        {
            bgr.CopyTo(canvas);
        }
    }

    /// <summary>A gray version for the detectors that need one channel; the caller disposes it if not null.</summary>
    public static Mat Gray(Mat image, out Mat? converted)
    {
        if (image.Channels() == 1)
        {
            converted = null;
            return image;
        }
        converted = new Mat();
        Cv2.CvtColor(image, converted, image.Channels() == 4 ? ColorConversionCodes.BGRA2GRAY : ColorConversionCodes.BGR2GRAY);
        return converted;
    }

    public static readonly Scalar Red = new(0, 0, 255);
    public static readonly Scalar Green = new(0, 220, 0);
    public static readonly Scalar Yellow = new(0, 230, 255);
}

[Node("detection.hough-lines", "Hough lines", Category = "Detection",
    Description = "Finds straight line segments in an edge mask (probabilistic Hough transform) and draws them on the image.")]
public sealed class HoughLinesNode : Node, ITableProducer
{
    public const string EdgesPort = "edges";
    public const string ImagePort = "image";
    public const string OutputPort = "out";
    public const string CountPort = "count";
    public const string TablePort = "table";

    private static readonly string[] Columns = ["X1", "Y1", "X2", "Y2", "Length", "Angle"];

    public HoughLinesNode()
    {
        AddInput(EdgesPort, "Edges", PortType.BinaryMask);
        AddInput(ImagePort, "Image", PortType.Image);
        AddOutput(OutputPort, "Overlay", PortType.Image);
        AddOutput(CountPort, "Lines", PortType.Number);
        AddOutput(TablePort, "Lines table", PortType.Table);
    }

    [Param("Votes", Min = 1, Max = 500, Description = "How many edge pixels must lie on a line for it to count. Lower = more (and shorter) lines.")]
    public int Votes { get => _votes; set => SetParameter(ref _votes, value); }
    private int _votes = 50;

    [Param("Min length", Min = 0, Max = 2000, Description = "Shorter segments are ignored (pixels).")]
    public int MinLength { get => _minLength; set => SetParameter(ref _minLength, value); }
    private int _minLength = 30;

    [Param("Max gap", Min = 0, Max = 500, Description = "Gaps up to this size are bridged: the parts count as one segment.")]
    public int MaxGap { get => _maxGap; set => SetParameter(ref _maxGap, value); }
    private int _maxGap = 10;

    [Param("Thickness", Min = 1, Max = 10)]
    public int Thickness { get => _thickness; set => SetParameter(ref _thickness, value); }
    private int _thickness = 2;

    public IReadOnlyList<string> GetTableColumns(string outputPortId) => Columns;

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        Mat edges = inputs.GetImage(EdgesPort);
        Mat image = inputs.GetImage(ImagePort);
        InputMatching.RequireSameSize(edges, "Edges", image, "Image");

        // Every edge pixel votes for all lines through it (rho, theta); lines with enough votes win.
        // "P" = probabilistic: returns finite SEGMENTS (end points), not infinite lines. Resolution 1 px, 1 degree.
        LineSegmentPoint[] lines = Cv2.HoughLinesP(edges, 1, Math.PI / 180, Votes, MinLength, MaxGap);

        Mat overlay = outputs.CreateImage(OutputPort);
        Detections.Canvas(image, overlay);
        var rows = new List<IReadOnlyList<double>>();
        foreach (LineSegmentPoint line in lines)
        {
            Cv2.Line(overlay, line.P1, line.P2, Detections.Red, Thickness, LineTypes.AntiAlias);
            double dx = line.P2.X - line.P1.X, dy = line.P2.Y - line.P1.Y;
            // Angle of an undirected line, counter-clockwise from horizontal (y points down), in -90..90.
            double angle = Math.Atan2(-dy, dx) * 180 / Math.PI;
            angle = angle > 90 ? angle - 180 : angle <= -90 ? angle + 180 : angle;
            rows.Add([line.P1.X, line.P1.Y, line.P2.X, line.P2.Y, Math.Sqrt(dx * dx + dy * dy), angle]);
        }
        outputs.SetNumber(CountPort, lines.Length);
        outputs.SetTable(TablePort, new MeasurementTable(Columns, rows));
    }
}

[Node("detection.hough-circles", "Hough circles", Category = "Detection",
    Description = "Finds circles (Hough gradient method) and draws them on the image.")]
public sealed class HoughCirclesNode : Node, ITableProducer
{
    public const string InputPort = "in";
    public const string OutputPort = "out";
    public const string CountPort = "count";
    public const string TablePort = "table";

    private static readonly string[] Columns = ["X", "Y", "Radius"];

    public HoughCirclesNode()
    {
        AddInput(InputPort, "Image", PortType.Image);
        AddOutput(OutputPort, "Overlay", PortType.Image);
        AddOutput(CountPort, "Circles", PortType.Number);
        AddOutput(TablePort, "Circles table", PortType.Table);
    }

    [Param("Min distance", Min = 1, Max = 1000, Description = "Smallest distance between two centres (pixels).")]
    public int MinDistance { get => _minDistance; set => SetParameter(ref _minDistance, value); }
    private int _minDistance = 20;

    [Param("Edge threshold", Min = 1, Max = 500, Description = "High threshold of the internal Canny edge detector.")]
    public int EdgeThreshold { get => _edgeThreshold; set => SetParameter(ref _edgeThreshold, value); }
    private int _edgeThreshold = 100;

    [Param("Votes", Min = 1, Max = 300, Description = "Accumulator threshold for centres. Lower = more circles, also false ones.")]
    public int Votes { get => _votes; set => SetParameter(ref _votes, value); }
    private int _votes = 30;

    [Param("Min radius", Min = 0, Max = 2000)]
    public int MinRadius { get => _minRadius; set => SetParameter(ref _minRadius, value); }
    private int _minRadius;

    [Param("Max radius", Min = 0, Max = 2000, Description = "0 = no limit.")]
    public int MaxRadius { get => _maxRadius; set => SetParameter(ref _maxRadius, value); }
    private int _maxRadius;

    public IReadOnlyList<string> GetTableColumns(string outputPortId) => Columns;

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        Mat image = inputs.GetImage(InputPort);
        Mat gray = Detections.Gray(image, out Mat? converted);
        using Mat? ownedGray = converted;

        // Gradient method: edges (Canny) vote along their gradient direction for possible centres; centres
        // with enough votes get the radius best supported by the edges around them.
        CircleSegment[] circles = Cv2.HoughCircles(gray, HoughModes.Gradient, 1, MinDistance, EdgeThreshold, Votes,
            MinRadius, MaxRadius);

        Mat overlay = outputs.CreateImage(OutputPort);
        Detections.Canvas(image, overlay);
        var rows = new List<IReadOnlyList<double>>();
        foreach (CircleSegment circle in circles)
        {
            var centre = new Point((int)Math.Round(circle.Center.X), (int)Math.Round(circle.Center.Y));
            Cv2.Circle(overlay, centre, (int)Math.Round(circle.Radius), Detections.Green, 2, LineTypes.AntiAlias);
            Cv2.Circle(overlay, centre, 2, Detections.Red, -1, LineTypes.AntiAlias);
            rows.Add([circle.Center.X, circle.Center.Y, circle.Radius]);
        }
        outputs.SetNumber(CountPort, circles.Length);
        outputs.SetTable(TablePort, new MeasurementTable(Columns, rows));
    }
}

/// <summary>Corner measure of the Corners node.</summary>
public enum CornerMethod
{
    [Description("Shi-Tomasi: the smaller eigenvalue of the structure tensor - a corner changes in EVERY direction.")]
    ShiTomasi,

    [Description("Harris: det - k * trace^2 of the structure tensor; the classic corner detector.")]
    Harris
}

[Node("detection.corners", "Corners", Category = "Detection",
    Description = "Finds the strongest corners (Shi-Tomasi or Harris) and marks them on the image.")]
public sealed class CornersNode : Node, ITableProducer
{
    public const string InputPort = "in";
    public const string OutputPort = "out";
    public const string CountPort = "count";
    public const string TablePort = "table";

    private static readonly string[] Columns = ["X", "Y"];

    public CornersNode()
    {
        AddInput(InputPort, "Image", PortType.Image);
        AddOutput(OutputPort, "Overlay", PortType.Image);
        AddOutput(CountPort, "Corners", PortType.Number);
        AddOutput(TablePort, "Corners table", PortType.Table);
    }

    [Param("Method")]
    public CornerMethod Method { get => _method; set => SetParameter(ref _method, value); }
    private CornerMethod _method = CornerMethod.ShiTomasi;

    [Param("Max corners", Min = 1, Max = 2000)]
    public int MaxCorners { get => _maxCorners; set => SetParameter(ref _maxCorners, value); }
    private int _maxCorners = 100;

    [Param("Quality", Min = 0.001, Max = 0.5, Logarithmic = true,
        Description = "A corner must be at least this fraction of the strongest one. Lower = more corners.")]
    public double Quality { get => _quality; set => SetParameter(ref _quality, value); }
    private double _quality = 0.01;

    [Param("Min distance", Min = 1, Max = 200, Description = "Corners closer than this to a stronger one are dropped (pixels).")]
    public int MinDistance { get => _minDistance; set => SetParameter(ref _minDistance, value); }
    private int _minDistance = 10;

    public IReadOnlyList<string> GetTableColumns(string outputPortId) => Columns;

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        Mat image = inputs.GetImage(InputPort);
        Mat gray = Detections.Gray(image, out Mat? converted);
        using Mat? ownedGray = converted;

        // Both measures come from the structure tensor (gradients summed over a 3 x 3 window); the best
        // corners are kept, at least Min distance apart, at most Max corners.
        Point2f[] corners = Cv2.GoodFeaturesToTrack(gray, MaxCorners, Quality, MinDistance, null!, 3,
            Method == CornerMethod.Harris, 0.04);

        Mat overlay = outputs.CreateImage(OutputPort);
        Detections.Canvas(image, overlay);
        foreach (Point2f corner in corners)
        {
            var point = new Point((int)Math.Round(corner.X), (int)Math.Round(corner.Y));
            Cv2.Circle(overlay, point, 4, Detections.Red, 2, LineTypes.AntiAlias);
        }
        outputs.SetNumber(CountPort, corners.Length);
        outputs.SetTable(TablePort, new MeasurementTable(Columns,
            corners.Select(c => (IReadOnlyList<double>)[c.X, c.Y]).ToList()));
    }
}

/// <summary>How a template is compared with the image.</summary>
public enum MatchMethod
{
    [Description("Normalized correlation coefficient: 1 = perfect match; insensitive to brightness and contrast changes.")]
    Correlation,

    [Description("Normalized squared difference, shown as 1 - difference: 1 = identical pixels.")]
    SquaredDifference
}

[Node("detection.template-match", "Template matching", Category = "Detection",
    Description = "Finds where a small template image appears in the image; marks every match above the threshold.")]
public sealed class TemplateMatchNode : Node, ITableProducer
{
    public const string ImagePort = "image";
    public const string TemplatePort = "template";
    public const string OutputPort = "out";
    public const string ScorePort = "score";
    public const string BestPort = "best";
    public const string TablePort = "table";

    private static readonly string[] Columns = ["X", "Y", "Width", "Height", "Score"];

    public TemplateMatchNode()
    {
        AddInput(ImagePort, "Image", PortType.Image);
        AddInput(TemplatePort, "Template", PortType.Image);
        AddOutput(OutputPort, "Overlay", PortType.Image);
        AddOutput(ScorePort, "Score map", PortType.GrayImage);
        AddOutput(BestPort, "Best score", PortType.Number);
        AddOutput(TablePort, "Matches", PortType.Table);
    }

    [Param("Method")]
    public MatchMethod Method { get => _method; set => SetParameter(ref _method, value); }
    private MatchMethod _method = MatchMethod.Correlation;

    [Param("Threshold", Min = 0, Max = 1, Description = "Matches with a lower score (0..1) are ignored.")]
    public double Threshold { get => _threshold; set => SetParameter(ref _threshold, value); }
    private double _threshold = 0.8;

    [Param("Max matches", Min = 1, Max = 100)]
    public int MaxMatches { get => _maxMatches; set => SetParameter(ref _maxMatches, value); }
    private int _maxMatches = 10;

    public IReadOnlyList<string> GetTableColumns(string outputPortId) => Columns;

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        Mat image = inputs.GetImage(ImagePort);
        Mat template = inputs.GetImage(TemplatePort);
        if (template.Width > image.Width || template.Height > image.Height)
        {
            throw new InvalidOperationException(
                $"The template ({template.Width} x {template.Height}) is larger than the image ({image.Width} x {image.Height}).");
        }

        // Both with the same number of channels (gray + colour -> colour), as in Arithmetic.
        int channels = Math.Max(image.Channels(), template.Channels());
        Mat left = InputMatching.WithChannels(image, channels, out Mat? convertedImage);
        using Mat? ownedImage = convertedImage;
        Mat right = InputMatching.WithChannels(template, channels, out Mat? convertedTemplate);
        using Mat? ownedTemplate = convertedTemplate;

        // The template slides over every position; each position gets a score. The score map is smaller than
        // the image by the template size - (W - w + 1) x (H - h + 1) - its pixel (x, y) = template at (x, y).
        using var scores = new Mat();
        if (Method == MatchMethod.Correlation)
        {
            Cv2.MatchTemplate(left, right, scores, TemplateMatchModes.CCoeffNormed);
        }
        else
        {
            using var difference = new Mat();
            Cv2.MatchTemplate(left, right, difference, TemplateMatchModes.SqDiffNormed);
            difference.ConvertTo(scores, MatType.CV_32F, -1, 1); // similarity = 1 - difference: higher = better
        }

        scores.ConvertTo(outputs.CreateImage(ScorePort), MatType.CV_8U, 255); // 0..1 -> 0..255 (negatives -> 0)
        Cv2.MinMaxLoc(scores, out double _, out double best);
        outputs.SetNumber(BestPort, best);

        // Several matches: take the best position, then blank out its neighbourhood (one template size) so
        // the next best is a DIFFERENT match, not the same one shifted by a pixel (non-maximum suppression).
        Mat overlay = outputs.CreateImage(OutputPort);
        Detections.Canvas(image, overlay);
        var rows = new List<IReadOnlyList<double>>();
        for (int i = 0; i < MaxMatches; i++)
        {
            Cv2.MinMaxLoc(scores, out double _, out double score, out Point _, out Point at);
            if (score < Threshold)
            {
                break;
            }
            var match = new Rect(at.X, at.Y, right.Width, right.Height);
            Cv2.Rectangle(overlay, match, Detections.Yellow, 2);
            rows.Add([match.X, match.Y, match.Width, match.Height, score]);
            Cv2.Rectangle(scores, new Rect(at.X - right.Width / 2, at.Y - right.Height / 2, right.Width, right.Height),
                Scalar.All(-1), thickness: -1);
        }
        outputs.SetTable(TablePort, new MeasurementTable(Columns, rows));
    }
}
