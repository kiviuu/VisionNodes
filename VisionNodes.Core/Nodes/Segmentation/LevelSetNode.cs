using OpenCvSharp;
using VisionNodes.Core.Algorithms;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;

namespace VisionNodes.Core.Nodes.Segmentation;

/// <summary>
/// The level set (morphological Chan-Vese or geodesic active contour): a region whose border moves until it divides
/// the image into object and background - see <see cref="LevelSet"/>.
/// </summary>
/// <remarks>
/// The geometric sibling of <see cref="ActiveContourNode"/>: no points, so the region can split into several objects,
/// merge and get holes. Starts from the Start mask when connected, otherwise from the box's ellipse (drawn on the
/// preview) or a checkerboard over the whole image.
/// </remarks>
[Node("segmentation.level-set", "Level set", Category = "Segmentation",
    Description = "Active contours as a region (morphological level sets): Chan-Vese splits the image into two uniform " +
                  "regions without needing edges; the geodesic contour stops on edges. Objects may split, merge and have holes.")]
[PickOnImage(nameof(BoxX), nameof(BoxY), nameof(BoxWidth), nameof(BoxHeight), Overlay = MaskPort)]
public sealed class LevelSetNode : Node
{
    public const string InputPort = "in";
    public const string StartPort = "start";
    public const string MaskPort = "mask";
    public const string OverlayPort = "overlay";
    public const string StoppingPort = "stopping";
    public const string IterationsPort = "iterations";

    public LevelSetNode()
    {
        AddInput(InputPort, "Image", PortType.Image);
        // Optional: without it, the Start parameter decides.
        AddInput(StartPort, "Start", PortType.BinaryMask, optional: true);
        AddOutput(MaskPort, "Object", PortType.BinaryMask);
        AddOutput(OverlayPort, "Contour", PortType.Image);
        // Optional: only the geodesic model has a stopping image.
        AddOutput(StoppingPort, "Stopping image", PortType.GrayImage, optional: true);
        AddOutput(IterationsPort, "Iterations", PortType.Number);
    }

    [Param("Model", Description = "Chan-Vese: two uniform regions, no edges needed. Geodesic: the contour stops on edges.")]
    public LevelSetModel Model { get => _model; set => SetParameter(ref _model, value); }
    private LevelSetModel _model = LevelSetModel.ChanVese;

    [Param("Start", Description = "Where the contour starts when no Start mask is connected.")]
    public LevelSetStart Start { get => _start; set => SetParameter(ref _start, value); }
    private LevelSetStart _start = LevelSetStart.Box;

    [Param("Box X", Min = 0, Description = "Start Box: the filled ellipse inscribed in this box - draw it on the image in the preview (Pick). Width or height 0 = the image minus a 10 % margin.")]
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

    [Param("Square size", Min = 2, Max = 100, Description = "Start Checkerboard: the squares' size in pixels. Smaller finds smaller objects sooner.")]
    public int SquareSize { get => _squareSize; set => SetParameter(ref _squareSize, value); }
    private int _squareSize = 5;

    [Param("Iterations", Min = 1, Max = 5000, Description = "The most iterations; it stops earlier when the region no longer changes (the Iterations output says when).")]
    public int Iterations { get => _iterations; set => SetParameter(ref _iterations, value); }
    private int _iterations = 200;

    [Param("Smoothing", Min = 0, Max = 8, Description = "Smoothing steps per iteration (the curvature term): higher = smoother, rounder outlines, small objects vanish. 1-4 is usual.")]
    public int Smoothing { get => _smoothing; set => SetParameter(ref _smoothing, value); }
    private int _smoothing = 1;

    [Param("Lambda 1 (inside)", Min = 0.01, Max = 100, Logarithmic = true, Description = "Chan-Vese: how much the inside must be uniform. Higher than Lambda 2 = the outside may vary more than the inside.")]
    public double Lambda1 { get => _lambda1; set => SetParameter(ref _lambda1, value); }
    private double _lambda1 = 1;

    [Param("Lambda 2 (outside)", Min = 0.01, Max = 100, Logarithmic = true, Description = "Chan-Vese: how much the outside must be uniform. Higher than Lambda 1 = the inside may vary more than the outside.")]
    public double Lambda2 { get => _lambda2; set => SetParameter(ref _lambda2, value); }
    private double _lambda2 = 1;

    [Param("Balloon", Min = -5, Max = 5, Step = 0.1, Description = "Geodesic: negative shrinks the contour (start around the object), positive grows it (start inside), where the edges are weak. 0 = only the edges move it.")]
    public double Balloon { get => _balloon; set => SetParameter(ref _balloon, value); }
    private double _balloon = -1;

    [Param("Edge sigma", Min = 0.5, Max = 20, Step = 0.5, Description = "Geodesic: Gaussian blur (pixels) before the gradient - higher ignores noise and fine texture.")]
    public double EdgeSigma { get => _edgeSigma; set => SetParameter(ref _edgeSigma, value); }
    private double _edgeSigma = 2;

    [Param("Edge alpha", Min = 1, Max = 10000, Logarithmic = true, Description = "Geodesic: how strongly a gradient counts as an edge (the image in 0..1) - higher = weaker edges stop the contour too.")]
    public double EdgeAlpha { get => _edgeAlpha; set => SetParameter(ref _edgeAlpha, value); }
    private double _edgeAlpha = 100;

    [Param("Threshold", Min = 0, Max = 1, Step = 0.01, Description = "Geodesic: the balloon pushes only where the stopping image is above Threshold / |Balloon| - below, an edge stops it. 0 = automatic (the stopping image's 40th percentile).")]
    public double Threshold { get => _threshold; set => SetParameter(ref _threshold, value); }
    private double _threshold;

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        Mat input = inputs.GetImage(InputPort);
        // Gray stays gray, BGRA loses its alpha: Chan-Vese compares the colours, never the transparency.
        Mat image = InputMatching.WithChannels(input, input.Channels() == 1 ? 1 : 3, out Mat? converted);
        using Mat? ownedImage = converted;

        Mat start;
        bool showStart = true;
        if (inputs.TryGetImage(StartPort) is { } mask)
        {
            if (mask.Size() != image.Size())
            {
                throw new InvalidOperationException(
                    $"The start mask ({mask.Width} x {mask.Height}) and the image ({image.Width} x {image.Height}) differ in size.");
            }
            start = LevelSet.FromMask(mask);
        }
        else if (Start == LevelSetStart.Checkerboard)
        {
            start = LevelSet.Checkerboard(image.Size(), SquareSize);
            showStart = false; // a checkerboard's outline would hide the image
        }
        else
        {
            start = LevelSet.Ellipse(image.Size(), StartBox(image.Size()));
        }

        using (start)
        {
            var settings = new LevelSetSettings(Model, Iterations, Smoothing, Lambda1, Lambda2, Balloon, EdgeSigma, EdgeAlpha, Threshold);
            LevelSetResult result = LevelSet.Run(image, start, settings, cancellationToken);
            // Hand the result's Mats over first: from here the evaluator owns (and disposes) them, also if drawing the
            // overlay fails. The mask stays valid for the overlay - outputs live until the evaluation is done.
            outputs.SetImage(MaskPort, result.Mask);
            if (result.StoppingImage is not null)
            {
                outputs.SetImage(StoppingPort, result.StoppingImage);
            }
            outputs.SetImage(OverlayPort, LevelSet.Overlay(image, showStart ? start : null, result.Mask));
            outputs.SetNumber(IterationsPort, result.Iterations);
        }
    }

    /// <summary>The box, kept on the image; none drawn = the image minus a 10 % margin (as GrabCut and Active contour).</summary>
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
