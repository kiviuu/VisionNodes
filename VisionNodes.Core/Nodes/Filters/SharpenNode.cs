using OpenCvSharp;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;

namespace VisionNodes.Core.Nodes.Filters;

/// <summary>
/// Unsharp masking: out = in + Amount x (in - blurred). The "unsharp mask" is the blurred copy; what is NOT in
/// it - the detail - is added back, stronger.
/// </summary>
/// <remarks>
/// Why a node and not a pipeline of existing ones: "in - blurred" is negative on the dark side of every edge.
/// The Arithmetic node works in 8 bits with saturation (below 0 -> 0), so that half would be lost and only one
/// side of each edge would be sharpened. Here AddWeighted computes the whole formula in one step, with the
/// negative part intact, and rounds/clips only the final result.
/// </remarks>
[Node("filter.unsharp-mask", "Sharpen (unsharp mask)", Category = "Filters",
    Description = "Sharpens: adds back the difference between the image and its blurred copy - stronger edges and detail.")]
public sealed class SharpenNode : Node
{
    public const string InputPort = "in";
    public const string OutputPort = "out";

    public SharpenNode()
    {
        AddInput(InputPort, "Image", PortType.Image);
        // Follows the input, at most GrayImage (like Gaussian blur): colour stays colour, gray stays gray.
        AddOutput(OutputPort, "Sharpened", PortType.GrayImage, typeFrom: [InputPort]);
    }

    [Param("Amount", Min = 0, Max = 5, Description = "How much detail is added back: 0 = unchanged, 1 = the detail doubled.")]
    public double Amount { get => _amount; set => SetParameter(ref _amount, value); }
    private double _amount = 1;

    [Param("Radius", Min = 0.3, Max = 20, Logarithmic = true,
        Description = "Sigma of the blur in pixels = the size of what gets sharpened: small = fine texture, large = bigger shapes (local contrast).")]
    public double Radius { get => _radius; set => SetParameter(ref _radius, value); }
    private double _radius = 1.5;

    [Param("Threshold", Min = 0, Max = 50,
        Description = "Leave pixels whose detail is smaller than this (in gray levels) unchanged - keeps flat areas and their noise smooth.")]
    public int Threshold { get => _threshold; set => SetParameter(ref _threshold, value); }
    private int _threshold;

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        double amount = Amount, radius = Radius;
        int threshold = Threshold;
        if (!(amount >= 0))
        {
            throw new ArgumentOutOfRangeException(nameof(Amount), amount, "Amount must not be negative.");
        }
        if (!(radius > 0))
        {
            throw new ArgumentOutOfRangeException(nameof(Radius), radius, "Radius must be greater than 0.");
        }
        ArgumentOutOfRangeException.ThrowIfNegative(threshold, nameof(Threshold));

        Mat input = inputs.GetImage(InputPort);
        using var blurred = new Mat();
        Cv2.GaussianBlur(input, blurred, new Size(0, 0), radius); // size 0 = derived from sigma

        // in + Amount * (in - blurred) = (1 + Amount) * in - Amount * blurred. AddWeighted computes it per pixel
        // in floating point and rounds / clips only the result, so the negative side of edges is not lost.
        Mat output = outputs.CreateImage(OutputPort);
        Cv2.AddWeighted(input, 1 + amount, blurred, -amount, 0, output);

        if (threshold > 0)
        {
            // Where the image hardly differs from its blur there is no real detail - only noise, or a smooth
            // gradient (sky, skin). Those pixels keep their original value.
            using var difference = new Mat();
            using var flat = new Mat();
            Cv2.Absdiff(input, blurred, difference);   // |in - blurred|, without losing the sign's half
            Cv2.Compare(difference, Scalar.All(threshold), flat, CmpTypes.LT);
            input.CopyTo(output, flat);                // a colour image gets a per-channel mask
        }
    }
}
