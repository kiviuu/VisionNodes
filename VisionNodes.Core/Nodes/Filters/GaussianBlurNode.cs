using OpenCvSharp;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;

namespace VisionNodes.Core.Nodes.Filters;

/// <summary>Gaussian blur (low-pass filter): smooths noise and fine detail.</summary>
[Node("filter.gaussian-blur", "Gaussian blur", Category = "Filters", Description = "Low-pass filter that smooths noise and fine detail.")]
public sealed class GaussianBlurNode : Node
{
    public const string InputPort = "in";
    public const string OutputPort = "out";

    public GaussianBlurNode()
    {
        AddInput(InputPort, "Image", PortType.Image);
        AddOutput(OutputPort, "Result", PortType.Image);
    }

    /// <summary>Standard deviation of the Gaussian, in pixels. Bigger = stronger blur. Must be &gt; 0.</summary>
    [Param("Sigma", Min = 0.1, Max = 50, Description = "Standard deviation in pixels.")]
    public double Sigma
    {
        get => _sigma;
        set => SetParameter(ref _sigma, value);
    }
    private double _sigma = 1.0;

    /// <summary>
    /// Kernel radius in pixels; the kernel size is 2 * radius + 1.
    /// 0 = automatic (OpenCV derives the size from Sigma, roughly 3 sigma on each side).
    /// </summary>
    /// <remarks>
    /// A radius instead of OpenCV's "ksize": ksize must be odd, so an even value would be an error.
    /// With a radius every non-negative value is valid - the invalid state simply cannot be expressed.
    /// </remarks>
    [Param("Kernel radius", Min = 0, Max = 50, Description = "0 = automatic (derived from Sigma).")]
    public int KernelRadius
    {
        get => _kernelRadius;
        set => SetParameter(ref _kernelRadius, value);
    }
    private int _kernelRadius;

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        // Snapshot parameters into locals (see LoadImageNode) and validate them.
        double sigma = Sigma;
        int radius = KernelRadius;
        if (!double.IsFinite(sigma) || sigma <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(Sigma), sigma, "Sigma must be greater than 0.");
        }
        ArgumentOutOfRangeException.ThrowIfNegative(radius, nameof(KernelRadius));

        int size = radius == 0 ? 0 : 2 * radius + 1;

        Mat source = inputs.GetImage(InputPort);
        Mat result = outputs.CreateImage(OutputPort);

        // BorderTypes.Reflect101 (default) mirrors the image at the edges, so borders
        // do not darken as they would with zero padding.
        Cv2.GaussianBlur(source, result, new Size(size, size), sigma);
    }
}
