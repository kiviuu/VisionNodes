using OpenCvSharp;
using VisionNodes.Core.Algorithms;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;

namespace VisionNodes.Core.Nodes.Segmentation;

/// <summary>
/// The parametric active contour (snake): a closed curve that starts around (or inside) an object and settles on its
/// edge - see <see cref="ActiveContour"/>.
/// </summary>
/// <remarks>
/// The start: the outline of the Start mask's largest object when it is connected (a threshold, Draw mask...),
/// otherwise the ellipse inscribed in the box - drawn on the preview like GrabCut's. The overlay output shows both
/// curves, the force field output what pulls them: the first thing to look at when the snake stops in the wrong place.
/// </remarks>
[Node("segmentation.active-contour", "Active contour", Category = "Segmentation",
    Description = "A snake: a closed curve that starts around or inside an object and settles on its edge - elastic, " +
                  "smooth, pulled by edges (Kass), optionally inflated (balloon) or drawn in from further away (GVF).")]
[PickOnImage(nameof(BoxX), nameof(BoxY), nameof(BoxWidth), nameof(BoxHeight), Overlay = MaskPort)]
public sealed class ActiveContourNode : Node
{
    public const string InputPort = "in";
    public const string StartPort = "start";
    public const string MaskPort = "mask";
    public const string OverlayPort = "overlay";
    public const string ForcePort = "force";
    public const string IterationsPort = "iterations";

    public ActiveContourNode()
    {
        AddInput(InputPort, "Image", PortType.Image);
        // Optional: without it, the ellipse in the box is the start.
        AddInput(StartPort, "Start", PortType.BinaryMask, optional: true);
        AddOutput(MaskPort, "Object", PortType.BinaryMask);
        AddOutput(OverlayPort, "Contour", PortType.Image);
        AddOutput(ForcePort, "Force field", PortType.Image);
        AddOutput(IterationsPort, "Iterations", PortType.Number);
    }

    [Param("Box X", Min = 0, Description = "The start without a Start mask: the ellipse inscribed in this box - draw it on the image in the preview (Pick), around the object (or inside it, with a positive Balloon). Width or height 0 = the image minus a 10 % margin.")]
    public int BoxX { get => _boxX; set => SetParameter(ref _boxX, value); }
    private int _boxX;

    [Param("Box Y", Min = 0)]
    public int BoxY { get => _boxY; set => SetParameter(ref _boxY, value); }
    private int _boxY;

    [Param("Box width", Min = 0)]
    public int BoxWidth { get => _boxWidth; set => SetParameter(ref _boxWidth, value); }
    private int _boxWidth;

    [Param("Box height", Min = 0)]
    public int BoxHeight { get => _boxHeight; set => SetParameter(ref _boxHeight, value); }
    private int _boxHeight;

    [Param("Points", Min = 8, Max = 1000, Description = "Points of the curve. More follow finer details, but are slower (the matrix grows with their square).")]
    public int Points { get => _points; set => SetParameter(ref _points, value); }
    private int _points = 200;

    [Param("External force", Description = "What pulls the curve: the edges right around it, or their Gradient Vector Flow, which reaches further and into concave parts.")]
    public SnakeForce Force { get => _force; set => SetParameter(ref _force, value); }
    private SnakeForce _force = SnakeForce.Edge;

    [Param("Sigma", Min = 0, Max = 20, Step = 0.5, Description = "Gaussian blur of the image first, in pixels: the edges reach further and noise matters less, but the curve stops a little off the exact edge. 0 = none.")]
    public double Sigma { get => _sigma; set => SetParameter(ref _sigma, value); }
    private double _sigma = 3;

    [Param("Alpha (elasticity)", Min = 0.0001, Max = 1, Logarithmic = true, Description = "Resistance to stretching: higher pulls the points together - the curve shrinks like a rubber band and cuts corners.")]
    public double Alpha { get => _alpha; set => SetParameter(ref _alpha, value); }
    private double _alpha = 0.01;

    [Param("Beta (rigidity)", Min = 0.001, Max = 100, Logarithmic = true, Description = "Resistance to bending: higher keeps the curve smooth and round, lower lets it follow sharp corners (and noise).")]
    public double Beta { get => _beta; set => SetParameter(ref _beta, value); }
    private double _beta = 0.1;

    [Param("Gamma (step)", Min = 0.001, Max = 1, Logarithmic = true, Description = "The inverse of the time step: higher = smaller, steadier moves (more iterations needed); lower = faster, but it may overshoot.")]
    public double Gamma { get => _gamma; set => SetParameter(ref _gamma, value); }
    private double _gamma = 0.01;

    [Param("Edge weight", Min = -5, Max = 5, Step = 0.1, Description = "Pull towards edges. Negative pushes the curve away from them.")]
    public double EdgeWeight { get => _edgeWeight; set => SetParameter(ref _edgeWeight, value); }
    private double _edgeWeight = 1;

    [Param("Line weight", Min = -5, Max = 5, Step = 0.1, Description = "Pull towards brightness: positive = to bright areas, negative = to dark ones (a dark object on a light background). 0 = edges only.")]
    public double LineWeight { get => _lineWeight; set => SetParameter(ref _lineWeight, value); }
    private double _lineWeight;

    [Param("Balloon", Min = -0.5, Max = 0.5, Step = 0.005, Description = "A constant push along the curve's normal: positive inflates it (start inside the object), negative deflates it (start around it). Helps it past weak edges and noise; too strong, and it pushes through the real edge too. 0 = the classic snake.")]
    public double Balloon { get => _balloon; set => SetParameter(ref _balloon, value); }
    private double _balloon;

    [Param("Max move", Min = 0.1, Max = 10, Step = 0.1, Description = "Pixels a point may move in one iteration at most: keeps the curve from jumping over an edge.")]
    public double MaxMove { get => _maxMove; set => SetParameter(ref _maxMove, value); }
    private double _maxMove = 1;

    [Param("Iterations", Min = 1, Max = 10000, Description = "The most iterations; it stops earlier when it has converged (the Iterations output says when).")]
    public int Iterations { get => _iterations; set => SetParameter(ref _iterations, value); }
    private int _iterations = 2500;

    [Param("Convergence", Min = 0, Max = 2, Step = 0.01, Description = "Stops when no point is further than this (pixels, |dx| + |dy|) from where it was in one of the last 10 iterations. 0 = always all iterations.")]
    public double Convergence { get => _convergence; set => SetParameter(ref _convergence, value); }
    private double _convergence = 0.1;

    [Param("GVF smoothing", Min = 0.01, Max = 0.25, Step = 0.01, Description = "Gradient Vector Flow only: how strongly the field is smoothed (mu) - higher spreads it more evenly into flat areas. Above 0.25 the diffusion would not be stable.")]
    public double GvfMu { get => _gvfMu; set => SetParameter(ref _gvfMu, value); }
    private double _gvfMu = 0.2;

    [Param("GVF iterations", Min = 1, Max = 500, Description = "Gradient Vector Flow only: diffusion steps - roughly how many pixels far from the edges the field reaches.")]
    public int GvfIterations { get => _gvfIterations; set => SetParameter(ref _gvfIterations, value); }
    private int _gvfIterations = 80;

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        Mat image = inputs.GetImage(InputPort);
        Mat gray = FrequencyDomain.Gray(image, out Mat? converted);
        using Mat? ownedGray = converted;

        Point2d[] start;
        if (inputs.TryGetImage(StartPort) is { } mask)
        {
            if (mask.Size() != image.Size())
            {
                throw new InvalidOperationException(
                    $"The start mask ({mask.Width} x {mask.Height}) and the image ({image.Width} x {image.Height}) differ in size.");
            }
            start = ActiveContour.FromMask(mask, Points);
        }
        else
        {
            start = ActiveContour.Ellipse(StartBox(image.Size()), Points);
        }

        var settings = new SnakeSettings(Alpha, Beta, Gamma, LineWeight, EdgeWeight, Balloon, Sigma, MaxMove, Iterations,
            Convergence, Force, GvfMu, GvfIterations);
        using SnakeResult result = ActiveContour.Run(gray, start, settings, cancellationToken);
        outputs.SetImage(MaskPort, ActiveContour.Fill(result.Final, image.Size()));
        outputs.SetImage(OverlayPort, ActiveContour.Overlay(image, result.Start, result.Final));
        outputs.SetImage(ForcePort, ActiveContour.ForcePicture(result));
        outputs.SetNumber(IterationsPort, result.Iterations);
    }

    /// <summary>The box, kept on the image; none drawn = the image minus a 10 % margin (as GrabCut).</summary>
    private Rect StartBox(Size size)
    {
        Rect box = BoxWidth > 0 && BoxHeight > 0
            ? new Rect(BoxX, BoxY, BoxWidth, BoxHeight).Intersect(new Rect(0, 0, size.Width, size.Height))
            : new Rect(size.Width / 10, size.Height / 10, size.Width * 8 / 10, size.Height * 8 / 10);
        if (box.Width < 2 || box.Height < 2)
        {
            throw new InvalidOperationException("The box does not overlap the image (or is smaller than 2 x 2 pixels).");
        }
        return box;
    }
}
