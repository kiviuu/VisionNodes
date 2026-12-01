using System.ComponentModel;
using OpenCvSharp;
using VisionNodes.Core.Algorithms;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;

namespace VisionNodes.Core.Nodes.Segmentation;

/// <summary>Repeatable randomness for algorithms that start from random guesses (k-means, GrabCut).</summary>
internal static class Repeatable
{
    // OpenCV's random generator (theRNG) is PER THREAD, so seeding it here affects only the current
    // evaluation - parallel batch workers do not disturb each other.
    private const ulong Seed = 0x5EED;

    /// <summary>Same image + same parameters = same result, every time (and on every machine).</summary>
    public static void SeedOpenCv() => Cv2.SetTheRNG(Seed);
}

[Node("segmentation.kmeans", "K-means clustering", Category = "Segmentation",
    Description = "Groups the pixels into K clusters of similar colour (or gray level). Labels + a posterized image.")]
public sealed class KMeansNode : Node
{
    public const string InputPort = "in";
    public const string LabelsPort = "labels";
    public const string PosterizedPort = "posterized";

    public KMeansNode()
    {
        AddInput(InputPort, "Image", PortType.Image);
        AddOutput(LabelsPort, "Clusters", PortType.Labels);
        AddOutput(PosterizedPort, "Posterized", PortType.Image);
    }

    [Param("Clusters (K)", Min = 2, Max = 16)]
    public int Clusters
    {
        get => _clusters;
        set => SetParameter(ref _clusters, value);
    }
    private int _clusters = 3;

    [Param("Attempts", Min = 1, Max = 10, Description = "Runs from different starting points; the best result is kept.")]
    public int Attempts
    {
        get => _attempts;
        set => SetParameter(ref _attempts, value);
    }
    private int _attempts = 3;

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        int k = Clusters, attempts = Attempts;
        ArgumentOutOfRangeException.ThrowIfLessThan(k, 2, nameof(Clusters));
        ArgumentOutOfRangeException.ThrowIfLessThan(attempts, 1, nameof(Attempts));

        Mat input = inputs.GetImage(InputPort);
        // Gray stays one feature per pixel, colour gives three (BGRA: transparency is ignored).
        Mat? converted = null;
        Mat image = input.Channels() == 4 ? InputMatching.WithChannels(input, 3, out converted) : input;
        using Mat? ownedImage = converted;
        Mat continuous = MatGuards.Continuous(image, out Mat? copy);
        using Mat? ownedCopy = copy;

        // k-means wants one SAMPLE PER ROW: an N x C float matrix (N pixels, C channels).
        // Reshape only reinterprets the same memory (no copy); ConvertTo then makes floats.
        using var samples = new Mat();
        using (Mat rows = continuous.Reshape(1, continuous.Rows * continuous.Cols))
        {
            rows.ConvertTo(samples, MatType.CV_32F);
        }

        using var bestLabels = new Mat();
        using var centers = new Mat();
        Repeatable.SeedOpenCv();
        // Stop after 20 iterations or when the centres move less than 1 gray level. KMeans++ start: the first
        // centres are spread out, which gives better clusters than purely random ones.
        Cv2.Kmeans(samples, k, bestLabels, new TermCriteria(CriteriaTypes.Eps | CriteriaTypes.MaxIter, 20, 1.0),
            attempts, KMeansFlags.PpCenters, centers);

        // Cluster numbers from k-means are arbitrary (they change with the start). Renumber them by brightness:
        // cluster 1 = the darkest centre. Then the same image always gives the same numbers.
        centers.GetArray(out float[] centerValues);
        int channels = continuous.Channels();
        int[] byBrightness = Enumerable.Range(0, k)
            .OrderBy(c => Enumerable.Range(0, channels).Sum(ch => centerValues[c * channels + ch]))
            .ToArray();

        Mat labels = outputs.CreateImage(LabelsPort);
        labels.Create(continuous.Rows, continuous.Cols, MatType.CV_32SC1);
        Mat posterized = outputs.CreateImage(PosterizedPort);
        posterized.Create(continuous.Rows, continuous.Cols, continuous.Type());

        using Mat clusterOfPixel = bestLabels.Reshape(1, continuous.Rows); // N x 1 -> rows x cols, same memory
        using var members = new Mat();
        for (int rank = 0; rank < k; rank++)
        {
            int cluster = byBrightness[rank];
            Cv2.Compare(clusterOfPixel, Scalar.All(cluster), members, CmpTypes.EQ);
            labels.SetTo(Scalar.All(rank + 1), members);
            // Posterized: every pixel gets the mean colour of its cluster (colour quantization).
            var colour = new Scalar(
                centerValues[cluster * channels],
                channels > 1 ? centerValues[cluster * channels + 1] : 0,
                channels > 2 ? centerValues[cluster * channels + 2] : 0);
            posterized.SetTo(colour, members);
        }
    }
}

/// <summary>What a pixel is compared with during region growing.</summary>
public enum GrowingMode
{
    [Description("With its neighbour that is already in the region: the region can follow a slow gradient far away.")]
    Floating,

    [Description("With the seed pixel: every pixel of the region is within Tolerance of the seed's value.")]
    Fixed
}

[Node("segmentation.region-growing", "Region growing", Category = "Segmentation",
    Description = "Grows a region from a seed pixel over all connected pixels with a similar value (flood fill).")]
[PickOnImage(nameof(SeedX), nameof(SeedY))] // the seed can be clicked on the input image in the preview
public sealed class RegionGrowingNode : Node
{
    public const string InputPort = "in";
    public const string OutputPort = "out";

    public RegionGrowingNode()
    {
        AddInput(InputPort, "Image", PortType.Image);
        AddOutput(OutputPort, "Region", PortType.BinaryMask);
    }

    [Param("Seed X", Min = 0, Description = "Column of the start pixel - or click it on the image in the preview (Pick).")]
    public int SeedX { get => _seedX; set => SetParameter(ref _seedX, value); }
    private int _seedX;

    [Param("Seed Y", Min = 0, Description = "Row of the start pixel.")]
    public int SeedY { get => _seedY; set => SetParameter(ref _seedY, value); }
    private int _seedY;

    [Param("Tolerance", Min = 0, Max = 255, Description = "Largest allowed difference, per channel, in gray levels.")]
    public int Tolerance { get => _tolerance; set => SetParameter(ref _tolerance, value); }
    private int _tolerance = 10;

    [Param("Mode")]
    public GrowingMode Mode { get => _mode; set => SetParameter(ref _mode, value); }
    private GrowingMode _mode = GrowingMode.Fixed;

    [Param("Connectivity")]
    public Connectivity Connectivity { get => _connectivity; set => SetParameter(ref _connectivity, value); }
    private Connectivity _connectivity = Connectivity.Four;

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        Mat input = inputs.GetImage(InputPort);
        int x = SeedX, y = SeedY, tolerance = Tolerance;
        if (x < 0 || y < 0 || x >= input.Width || y >= input.Height)
        {
            throw new InvalidOperationException(
                $"The seed ({x}, {y}) lies outside the image ({input.Width} x {input.Height}).");
        }
        Mat? converted = null; // FloodFill works on 1 or 3 channels
        Mat image = input.Channels() == 4 ? InputMatching.WithChannels(input, 3, out converted) : input;
        using Mat? ownedImage = converted;

        // FloodFill marks the region in a mask that is 2 pixels larger than the image (a frame that stops
        // the fill at the image border). MaskOnly: the IMAGE is not touched - important, it is a borrowed input.
        // Flags pack three things into one int: connectivity (4/8), the value written into the mask (255 << 8),
        // and the options.
        int flags = (Connectivity == Connectivity.Four ? 4 : 8) | (255 << 8) | (int)FloodFillFlags.MaskOnly
                    | (Mode == GrowingMode.Fixed ? (int)FloodFillFlags.FixedRange : 0);
        using var mask = new Mat(image.Rows + 2, image.Cols + 2, MatType.CV_8UC1, Scalar.All(0));
        Cv2.FloodFill(image, mask, new Point(x, y), Scalar.All(0), out Rect _, Scalar.All(tolerance), Scalar.All(tolerance),
            (FloodFillFlags)flags);

        using var inner = new Mat(mask, new Rect(1, 1, image.Cols, image.Rows)); // drop the 1-pixel frame
        inner.CopyTo(outputs.CreateImage(OutputPort));
    }
}

[Node("segmentation.grabcut", "GrabCut", Category = "Segmentation",
    Description = "Cuts the object out of a rectangle: learns the colours of object and background and separates them.")]
[PickOnImage(nameof(BoxX), nameof(BoxY), nameof(BoxWidth), nameof(BoxHeight))] // the box can be drawn on the preview
public sealed class GrabCutNode : Node
{
    public const string InputPort = "in";
    public const string OutputPort = "out";

    public GrabCutNode()
    {
        AddInput(InputPort, "Image", PortType.Image);
        AddOutput(OutputPort, "Object", PortType.BinaryMask);
    }

    [Param("Box X", Min = 0, Description = "The rectangle that surely contains the whole object - draw it on the image in the preview (Pick). Width or height 0 = the image minus a 10 % margin.")]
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

    [Param("Iterations", Min = 1, Max = 10, Description = "More = more refined, but slower.")]
    public int Iterations { get => _iterations; set => SetParameter(ref _iterations, value); }
    private int _iterations = 3;

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        Mat image = InputMatching.WithChannels(inputs.GetImage(InputPort), 3, out Mat? converted); // GrabCut needs BGR
        using Mat? ownedImage = converted;
        ArgumentOutOfRangeException.ThrowIfLessThan(Iterations, 1, nameof(Iterations));

        Rect box = BoxWidth > 0 && BoxHeight > 0
            ? new Rect(BoxX, BoxY, BoxWidth, BoxHeight).Intersect(new Rect(0, 0, image.Width, image.Height))
            : new Rect(image.Width / 10, image.Height / 10, image.Width * 8 / 10, image.Height * 8 / 10);
        if (box.Width < 2 || box.Height < 2)
        {
            throw new InvalidOperationException("The box does not overlap the image.");
        }

        // Everything outside the box is background for sure; inside, GrabCut models object and background
        // colours with Gaussian mixtures and separates them with a graph cut, a few times in a row.
        using var labels = new Mat();
        using var backgroundModel = new Mat();
        using var objectModel = new Mat();
        Repeatable.SeedOpenCv(); // the colour models start from a random k-means
        Cv2.GrabCut(image, labels, box, backgroundModel, objectModel, Iterations, GrabCutModes.InitWithRect);

        // The result has 4 values: 0 background, 1 object, 2 probably background, 3 probably object.
        // Object = the odd ones: (value AND 1) != 0.
        using var odd = new Mat();
        Cv2.BitwiseAnd(labels, Scalar.All(1), odd);
        Cv2.Compare(odd, Scalar.All(0), outputs.CreateImage(OutputPort), CmpTypes.NE);
    }
}
