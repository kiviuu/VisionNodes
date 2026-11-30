using OpenCvSharp;
using VisionNodes.Core.Algorithms;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;

namespace VisionNodes.Core.Nodes.Thresholding;

// All thresholding nodes turn a GrayImage into a BinaryMask (0 = background, 255 = foreground).
// This is THE place where a gray image becomes a mask - which is why the port types do not
// allow connecting a GrayImage directly to a mask input.

/// <summary>Common ports and the "Invert" parameter of the thresholding nodes.</summary>
public abstract class ThresholdNodeBase : Node
{
    public const string InputPort = "in";
    public const string MaskPort = "mask";

    protected ThresholdNodeBase()
    {
        AddInput(InputPort, "Gray", PortType.GrayImage);
        AddOutput(MaskPort, "Mask", PortType.BinaryMask);
    }

    // [Param] is Inherited = true, so the registry also finds parameters declared in a base class.
    [Param("Invert", Description = "Swap foreground and background (dark objects on a light background).")]
    public bool Invert
    {
        get => _invert;
        set => SetParameter(ref _invert, value);
    }
    private bool _invert;

    /// <summary>pixel &gt; t -> 255 (Binary), or the opposite (BinaryInv) when inverted.</summary>
    protected ThresholdTypes BinaryType => Invert ? ThresholdTypes.BinaryInv : ThresholdTypes.Binary;
}

[Node("threshold.fixed", "Threshold", Category = "Thresholding",
    Description = "Global threshold with a value chosen by hand: pixel > T -> foreground.")]
public sealed class FixedThresholdNode : ThresholdNodeBase
{
    [Param("Threshold", Min = 0, Max = 255)]
    public int Threshold
    {
        get => _threshold;
        set => SetParameter(ref _threshold, value);
    }
    private int _threshold = 128;

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken) =>
        Cv2.Threshold(inputs.GetImage(InputPort), outputs.CreateImage(MaskPort), Threshold, 255, BinaryType);
}

[Node("threshold.otsu", "Otsu threshold", Category = "Thresholding",
    Description = "Global threshold chosen automatically by Otsu's method (OpenCV implementation).")]
public sealed class OtsuThresholdNode : ThresholdNodeBase
{
    public const string ThresholdPort = "threshold";

    public OtsuThresholdNode() => AddOutput(ThresholdPort, "Threshold", PortType.Number);

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        // ThresholdTypes is a [Flags] enum: "| Otsu" tells OpenCV to ignore the given threshold (0)
        // and compute its own. The chosen value is returned, so we can expose it as a Number output.
        double threshold = Cv2.Threshold(inputs.GetImage(InputPort), outputs.CreateImage(MaskPort),
            0, 255, BinaryType | ThresholdTypes.Otsu);
        outputs.SetNumber(ThresholdPort, threshold);
    }
}

[Node("threshold.otsu-custom", "Otsu threshold (custom)", Category = "Thresholding",
    Description = "Otsu's method implemented in VisionNodes (Algorithms/Otsu.cs), for comparison with OpenCV.")]
public sealed class CustomOtsuThresholdNode : ThresholdNodeBase
{
    public const string ThresholdPort = "threshold";

    public CustomOtsuThresholdNode() => AddOutput(ThresholdPort, "Threshold", PortType.Number);

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        Mat gray = inputs.GetImage(InputPort);
        int threshold = Otsu.ComputeThreshold(gray); // the algorithm: our own code
        Cv2.Threshold(gray, outputs.CreateImage(MaskPort), threshold, 255, BinaryType); // applying it: trivial
        outputs.SetNumber(ThresholdPort, threshold);
    }
}

/// <summary>How the local threshold is computed from the neighbourhood.</summary>
/// <remarks>
/// Own enum instead of OpenCV's AdaptiveThresholdTypes: the names end up in project files,
/// and the file format should not change when a library renames its enum members.
/// </remarks>
public enum AdaptiveMethod
{
    /// <summary>Plain average of the neighbourhood.</summary>
    Mean,

    /// <summary>Gaussian-weighted average: closer pixels count more.</summary>
    Gaussian
}

[Node("threshold.adaptive", "Adaptive threshold", Category = "Thresholding",
    Description = "Local threshold per pixel: pixel > (neighbourhood average - C). Handles uneven lighting.")]
public sealed class AdaptiveThresholdNode : ThresholdNodeBase
{
    [Param("Method")]
    public AdaptiveMethod Method
    {
        get => _method;
        set => SetParameter(ref _method, value);
    }
    private AdaptiveMethod _method = AdaptiveMethod.Gaussian;

    // A radius again (block = 2r + 1): OpenCV requires an odd block size >= 3.
    [Param("Block radius", Min = 1, Max = 50, Description = "Neighbourhood size: (2 x radius + 1) pixels.")]
    public int BlockRadius
    {
        get => _blockRadius;
        set => SetParameter(ref _blockRadius, value);
    }
    private int _blockRadius = 5;

    [Param("C", Min = -50, Max = 50, Description = "Subtracted from the local average. Higher = fewer foreground pixels.")]
    public double C
    {
        get => _c;
        set => SetParameter(ref _c, value);
    }
    private double _c = 2;

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        int radius = BlockRadius;
        ArgumentOutOfRangeException.ThrowIfLessThan(radius, 1, nameof(BlockRadius));

        AdaptiveThresholdTypes method = Method == AdaptiveMethod.Mean
            ? AdaptiveThresholdTypes.MeanC
            : AdaptiveThresholdTypes.GaussianC;
        Cv2.AdaptiveThreshold(inputs.GetImage(InputPort), outputs.CreateImage(MaskPort),
            255, method, BinaryType, 2 * radius + 1, C);
    }
}
