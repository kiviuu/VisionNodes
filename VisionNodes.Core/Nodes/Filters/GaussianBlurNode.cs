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
        // The output FOLLOWS the input: colour in -> colour out, gray in -> gray out. GrayImage is the most
        // specific it can be: a blurred MASK is gray (blurring creates values between 0 and 255),
        // so mask in -> GrayImage out. Thanks to this, Grayscale -> Gaussian blur -> Otsu connects.
        AddOutput(OutputPort, "Result", PortType.GrayImage, typeFrom: [InputPort]);
    }

    /// <summary>Standard deviation of the Gaussian, in pixels. Bigger = stronger blur. Must be &gt; 0.</summary>
    // Logarithmic: the visible difference between sigma 0.5 and 1 is as large as between 10 and 20.
    // On a linear 0.1..50 slider all the interesting values were squeezed into the first few percent.
    [Param("Sigma", Min = 0.1, Max = 20, Logarithmic = true, Description = "Standard deviation in pixels.")]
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
    /// The radius only CUTS the Gaussian; it does not make the blur stronger. Beyond about 3 * sigma
    /// the weights are below 1 % of the centre weight, so a bigger radius changes nothing visible.
    /// </remarks>
    [Param("Kernel radius", Min = 0, Max = 30,
        Description = "0 = automatic. Truncates the Gaussian: values above ~3 x Sigma change nothing.")]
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
