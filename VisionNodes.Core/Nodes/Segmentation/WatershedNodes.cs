using System.ComponentModel;
using OpenCvSharp;
using VisionNodes.Core.Algorithms;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;

namespace VisionNodes.Core.Nodes.Segmentation;

/// <summary>How the distance between two pixels is measured.</summary>
public enum DistanceMetric
{
    [Description("Straight-line distance sqrt(dx^2 + dy^2). Circles stay round.")]
    Euclidean,

    [Description("|dx| + |dy| (city block, L1): steps only up/down/left/right. \"Circles\" become diamonds.")]
    CityBlock,

    [Description("max(|dx|, |dy|) (chessboard): diagonal steps cost 1 too. \"Circles\" become squares.")]
    Chessboard
}

[Node("segmentation.distance-transform", "Distance transform", Category = "Segmentation",
    Description = "For every object pixel: the distance to the nearest background pixel. Bright = deep inside an object.")]
public sealed class DistanceTransformNode : Node
{
    public const string InputPort = "in";
    public const string OutputPort = "out";
    public const string MaxPort = "max";

    public DistanceTransformNode()
    {
        AddInput(InputPort, "Mask", PortType.BinaryMask);
        AddOutput(OutputPort, "Distance", PortType.GrayImage);
        // The largest distance = radius of the biggest circle that fits into an object (half its "thickness").
        AddOutput(MaxPort, "Max distance", PortType.Number);
    }

    [Param("Metric")]
    public DistanceMetric Metric
    {
        get => _metric;
        set => SetParameter(ref _metric, value);
    }
    private DistanceMetric _metric = DistanceMetric.Euclidean;

    [Param("Normalize", Description = "Stretch so that the largest distance becomes 255. Off: distance x Scale.")]
    public bool Normalize
    {
        get => _normalize;
        set => SetParameter(ref _normalize, value);
    }
    private bool _normalize = true;

    [Param("Scale", Min = 0.1, Max = 50, Logarithmic = true,
        Description = "Normalize off: gray levels per pixel of distance (values above 255 are cut).")]
    public double Scale
    {
        get => _scale;
        set => SetParameter(ref _scale, value);
    }
    private double _scale = 1;

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        double scale = Scale;
        if (!(scale > 0))
        {
            throw new ArgumentOutOfRangeException(nameof(Scale), scale, "Scale must be greater than 0.");
        }

        // City block and chessboard distances are computed EXACTLY with a 3 x 3 mask (two passes over the
        // image, adding 1 per step). The Euclidean distance needs the "Precise" algorithm (Felzenszwalb);
        // a 3 x 3 or 5 x 5 mask would only approximate sqrt.
        (DistanceTypes type, DistanceTransformMasks maskSize) = Metric switch
        {
            DistanceMetric.Euclidean => (DistanceTypes.L2, DistanceTransformMasks.Precise),
            DistanceMetric.CityBlock => (DistanceTypes.L1, DistanceTransformMasks.Mask3),
            DistanceMetric.Chessboard => (DistanceTypes.C, DistanceTransformMasks.Mask3),
            _ => throw new ArgumentOutOfRangeException(nameof(Metric), Metric, null)
        };

        // The result is float (CV_32F): distances like 1.414 are not whole numbers.
        using var distance = new Mat();
        Cv2.DistanceTransform(inputs.GetImage(InputPort), distance, type, maskSize);
        Cv2.MinMaxLoc(distance, out double _, out double max);

        Mat result = outputs.CreateImage(OutputPort);
        if (Normalize)
        {
            // [0, max] -> [0, 255]. Thresholding this at 70 % (~180) is the classic way to find "sure"
            // object centres for watershed, independent of the object size.
            Cv2.Normalize(distance, result, 0, 255, NormTypes.MinMax, MatType.CV_8U);
        }
        else
        {
            // Absolute scale: the same distance gives the same gray level in every image (batch!).
            distance.ConvertTo(result, MatType.CV_8U, scale);
        }
        outputs.SetNumber(MaxPort, max);
    }
}

[Node("segmentation.watershed", "Watershed", Category = "Segmentation",
    Description = "Splits the mask into one region per seed by flooding the image from the seeds. Separates touching objects.")]
public sealed class WatershedNode : Node
{
    public const string ImagePort = "image";
    public const string SeedsPort = "seeds";
    public const string MaskPort = "mask";
    public const string OutputPort = "labels";

    public WatershedNode()
    {
        // Image: the "terrain" - region borders end up where the image changes most.
        // Seeds: labels 1..N (e.g. Connected components of the sure object centres); 0 = no seed.
        // Mask: the area to split; everything outside is background.
        AddInput(ImagePort, "Image", PortType.Image);
        AddInput(SeedsPort, "Seeds", PortType.Labels);
        AddInput(MaskPort, "Mask", PortType.BinaryMask);
        // Same numbers as the seeds; -1 = the border line between two regions.
        AddOutput(OutputPort, "Labels", PortType.Labels);
    }

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        Mat image = inputs.GetImage(ImagePort);
        Mat seeds = inputs.GetImage(SeedsPort);
        Mat mask = inputs.GetImage(MaskPort);
        InputMatching.RequireSameSize(image, "Image", seeds, "Seeds");
        InputMatching.RequireSameSize(image, "Image", mask, "Mask");

        // OpenCV's watershed works on 8-bit BGR images only.
        Mat bgr = InputMatching.WithChannels(image, 3, out Mat? converted);
        using Mat? ownedBgr = converted;

        // OpenCV's marker convention: 0 = unknown (to be flooded), 1, 2, 3... = seeds of the regions.
        // Our background needs a seed too, otherwise the objects would flood the whole image. So:
        //   outside the mask (no seed)  -> 1       = background seed
        //   seed k                      -> k + 1   = object seed
        //   inside the mask, no seed    -> 0       = decided by the flooding
        // The markers are modified IN PLACE by Watershed, and the seeds are a borrowed input, so we work
        // on our own copy - directly in the output Mat.
        Mat markers = outputs.CreateImage(OutputPort);
        seeds.ConvertTo(markers, MatType.CV_32S, 1, 1); // markers = seeds + 1
        using (var unknown = new Mat())
        {
            Cv2.Compare(seeds, Scalar.All(0), unknown, CmpTypes.EQ); // 255 where there is no seed...
            Cv2.BitwiseAnd(unknown, mask, unknown);                  // ...and inside the mask
            markers.SetTo(Scalar.All(0), unknown);
        }

        // Flooding: starting at the seeds, pixels are added in the order of the smallest colour difference
        // to an already labelled neighbour. Where two DIFFERENT regions meet, the pixel becomes -1.
        Cv2.Watershed(bgr, markers);

        // Back to the usual numbering: background 1 -> 0, object k + 1 -> k, borders stay -1.
        using (var borders = new Mat())
        {
            Cv2.Compare(markers, Scalar.All(-1), borders, CmpTypes.EQ);
            Cv2.Subtract(markers, Scalar.All(1), markers);
            markers.SetTo(Scalar.All(-1), borders);
        }

        RepairImageFrame(markers);
    }

    /// <summary>
    /// OpenCV's watershed marks the outermost 1-pixel frame of the image as border (-1) before flooding,
    /// so every result would have a white frame. Replace it by the neighbouring inner pixels.
    /// </summary>
    private static void RepairImageFrame(Mat markers)
    {
        if (markers.Rows < 3 || markers.Cols < 3)
        {
            return;
        }
        // A ROI ("region of interest") is a VIEW into the same pixels, not a copy - it must not outlive
        // markers, and disposing it frees only the header. CopyMakeBorder + Replicate rebuilds the frame
        // by repeating the outermost inner row / column.
        // Isolated is essential: for a ROI, CopyMakeBorder by default takes the border pixels from the
        // PARENT image where they exist - which would copy back exactly the -1 frame we want to replace.
        using var inner = new Mat(markers, new Rect(1, 1, markers.Cols - 2, markers.Rows - 2));
        using var repaired = new Mat();
        Cv2.CopyMakeBorder(inner, repaired, 1, 1, 1, 1, BorderTypes.Replicate | BorderTypes.Isolated);
        repaired.CopyTo(markers);
    }
}

[Node("segmentation.label-overlay", "Label overlay", Category = "Segmentation",
    Description = "Draws the labelled objects over the image: a transparent colour fill and an outline per object.")]
public sealed class LabelOverlayNode : Node
{
    public const string ImagePort = "image";
    public const string LabelsPort = "labels";
    public const string OutputPort = "out";

    public LabelOverlayNode()
    {
        AddInput(ImagePort, "Image", PortType.Image);
        AddInput(LabelsPort, "Labels", PortType.Labels);
        AddOutput(OutputPort, "Overlay", PortType.Image);
    }

    [Param("Opacity", Min = 0, Max = 1, Description = "Fill strength: 0 = outline only, 1 = solid colour.")]
    public double Opacity
    {
        get => _opacity;
        set => SetParameter(ref _opacity, value);
    }
    private double _opacity = 0.35;

    [Param("Outline", Min = 0, Max = 10, Description = "Outline width in pixels, inside each object. 0 = none.")]
    public int Outline
    {
        get => _outline;
        set => SetParameter(ref _outline, value);
    }
    private int _outline = 1;

    [Param("Numbers", Description = "Write each object's label number at its centre - the row number in Object features.")]
    public bool Numbers
    {
        get => _numbers;
        set => SetParameter(ref _numbers, value);
    }
    private bool _numbers;

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        double opacity = Opacity;
        int outline = Outline;
        bool numbers = Numbers;
        if (!(opacity is >= 0 and <= 1))
        {
            throw new ArgumentOutOfRangeException(nameof(Opacity), opacity, "Opacity must be between 0 and 1.");
        }
        ArgumentOutOfRangeException.ThrowIfNegative(outline, nameof(Outline));

        Mat image = inputs.GetImage(ImagePort);
        Mat labels = inputs.GetImage(LabelsPort);
        InputMatching.RequireSameSize(image, "Image", labels, "Labels");

        Mat background = InputMatching.WithChannels(image, 3, out Mat? converted);
        using Mat? ownedBackground = converted;

        // The same colours as "Colorize labels" and the preview of a Labels output.
        using var colours = new Mat();
        LabelColors.Colorize(labels, colours);

        // Object pixels: label != 0 (watershed borders, -1, count too - they are drawn white).
        using var objects = new Mat();
        Cv2.Compare(labels, Scalar.All(0), objects, CmpTypes.NE);

        Mat result = outputs.CreateImage(OutputPort);
        background.CopyTo(result);

        // Fill: result = (1 - opacity) * image + opacity * colour, but only on object pixels.
        using (var blended = new Mat())
        {
            Cv2.AddWeighted(background, 1 - opacity, colours, opacity, 0, blended);
            blended.CopyTo(result, objects);
        }

        if (outline > 0)
        {
            using var edges = new Mat();
            FindOutlines(labels, objects, outline, edges);
            colours.CopyTo(result, edges);
        }

        if (numbers)
        {
            DrawNumbers(result, labels);
        }
    }

    /// <summary>
    /// The label number in the middle of every object's bounding box: white text with a dark outline,
    /// readable on any colour (the same text drawn twice - thick black first, thin white on top).
    /// </summary>
    private static void DrawNumbers(Mat target, Mat labels)
    {
        const HersheyFonts Font = HersheyFonts.HersheySimplex;
        // Text size follows the image size, so numbers stay readable on large photos.
        double scale = Math.Max(0.4, Math.Min(target.Width, target.Height) / 900.0);
        int thickness = Math.Max(1, (int)Math.Round(scale * 1.5));

        foreach (LabelRegion region in LabelRegions.Find(labels))
        {
            string text = region.Label.ToString();
            Size size = Cv2.GetTextSize(text, Font, scale, thickness, out int baseline);
            // PutText's point is the LEFT end of the text's BASELINE, so shift by half the size to centre it.
            var origin = new Point(region.Box.X + region.Box.Width / 2 - size.Width / 2,
                region.Box.Y + region.Box.Height / 2 + size.Height / 2);
            Cv2.PutText(target, text, origin, Font, scale, Scalar.Black, thickness + 2, LineTypes.AntiAlias);
            Cv2.PutText(target, text, origin, Font, scale, Scalar.White, thickness, LineTypes.AntiAlias);
        }
    }

    /// <summary>
    /// Writes into <paramref name="outline"/> (0 / 255) the object pixels closer than <paramref name="width"/>
    /// pixels to a pixel with a DIFFERENT label.
    /// </summary>
    /// <remarks>
    /// Morphology on the label map itself: erosion takes the minimum label in the neighbourhood, dilation
    /// the maximum. If either differs from the pixel's own label, some neighbour belongs to another object
    /// (or to the background) - the pixel is on an outline. One pass for all objects at once, instead of
    /// finding and drawing the contours of each label separately. Morphology does not support 32-bit int
    /// images, so the labels go through float (exact for labels below 16 million).
    /// </remarks>
    private static void FindOutlines(Mat labels, Mat objects, int width, Mat outline)
    {
        using var asFloat = new Mat();
        using var eroded = new Mat();
        using var dilated = new Mat();
        using var differsBelow = new Mat();
        labels.ConvertTo(asFloat, MatType.CV_32F);
        using Mat element = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(2 * width + 1, 2 * width + 1));
        // The default border value for erode/dilate is "ignore": the image edge is not an outline.
        Cv2.Erode(asFloat, eroded, element);
        Cv2.Dilate(asFloat, dilated, element);

        Cv2.Compare(eroded, asFloat, differsBelow, CmpTypes.NE);
        Cv2.Compare(dilated, asFloat, outline, CmpTypes.NE);
        Cv2.BitwiseOr(outline, differsBelow, outline);
        Cv2.BitwiseAnd(outline, objects, outline); // only on objects, the background stays untouched
    }
}
