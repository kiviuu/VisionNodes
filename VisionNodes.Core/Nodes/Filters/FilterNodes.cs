using OpenCvSharp;
using VisionNodes.Core.Algorithms;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;

namespace VisionNodes.Core.Nodes.Filters;

/// <summary>Median filter: every pixel becomes the MEDIAN of its neighbourhood.</summary>
[Node("filter.median", "Median blur", Category = "Filters",
    Description = "Replaces each pixel with the median of its neighbourhood. Removes salt-and-pepper noise, keeps edges sharp.")]
public sealed class MedianBlurNode : Node
{
    public const string InputPort = "in";
    public const string OutputPort = "out";

    public MedianBlurNode()
    {
        AddInput(InputPort, "Image", PortType.Image);
        // A median never invents new values - it always picks one of the existing ones. On a 0/255 mask
        // the result is again 0/255, so mask in -> MASK out (unlike Gaussian blur): the classic way to
        // clean isolated specks from a thresholded image.
        AddOutput(OutputPort, "Result", PortType.BinaryMask, typeFrom: [InputPort]);
    }

    [Param("Radius", Min = 1, Max = 15, Description = "Neighbourhood of (2 x radius + 1) squared pixels.")]
    public int Radius
    {
        get => _radius;
        set => SetParameter(ref _radius, value);
    }
    private int _radius = 1;

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        int radius = Radius;
        ArgumentOutOfRangeException.ThrowIfLessThan(radius, 1, nameof(Radius));

        // ksize must be odd and > 1 - a radius cannot express an invalid size (see GaussianBlurNode).
        // Sizes above 5 work for 8-bit images only, which is all this app uses.
        Cv2.MedianBlur(inputs.GetImage(InputPort), outputs.CreateImage(OutputPort), 2 * radius + 1);
    }
}

/// <summary>
/// Bilateral filter: a Gaussian blur whose weights ALSO fall off with the difference in intensity,
/// so pixels on the other side of an edge barely contribute. Smooths flat areas, keeps edges.
/// </summary>
[Node("filter.bilateral", "Bilateral filter", Category = "Filters",
    Description = "Edge-preserving smoothing: averages only pixels that are close AND similar in intensity.")]
public sealed class BilateralFilterNode : Node
{
    public const string InputPort = "in";
    public const string OutputPort = "out";

    public BilateralFilterNode()
    {
        AddInput(InputPort, "Image", PortType.Image);
        // Averages create new values (mask edges become gray), so like Gaussian blur: at most GrayImage.
        AddOutput(OutputPort, "Result", PortType.GrayImage, typeFrom: [InputPort]);
    }

    [Param("Sigma color", Min = 1, Max = 200, Logarithmic = true,
        Description = "How different two intensities may be and still be averaged. Small = keeps even weak edges.")]
    public double SigmaColor
    {
        get => _sigmaColor;
        set => SetParameter(ref _sigmaColor, value);
    }
    private double _sigmaColor = 40;

    [Param("Sigma space", Min = 0.5, Max = 15, Logarithmic = true,
        Description = "Spatial reach in pixels, as the sigma of a Gaussian blur.")]
    public double SigmaSpace
    {
        get => _sigmaSpace;
        set => SetParameter(ref _sigmaSpace, value);
    }
    private double _sigmaSpace = 3;

    [Param("Radius", Min = 0, Max = 15,
        Description = "0 = automatic (from Sigma space). The filter is slow: time grows with radius squared.")]
    public int Radius
    {
        get => _radius;
        set => SetParameter(ref _radius, value);
    }
    private int _radius;

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        double sigmaColor = SigmaColor, sigmaSpace = SigmaSpace;
        int radius = Radius;
        if (!(sigmaColor > 0) || !(sigmaSpace > 0))
        {
            throw new ArgumentOutOfRangeException(nameof(SigmaColor), "Both sigmas must be greater than 0.");
        }
        ArgumentOutOfRangeException.ThrowIfNegative(radius, nameof(Radius));

        Mat source = inputs.GetImage(InputPort);
        if (source.Channels() == 4)
        {
            // OpenCV's bilateral filter supports 1 and 3 channels only.
            throw new InvalidOperationException("Bilateral filter does not support images with transparency (4 channels).");
        }

        // d = diameter of the neighbourhood; d <= 0 means "derive it from sigmaSpace".
        int diameter = radius == 0 ? 0 : 2 * radius + 1;
        Cv2.BilateralFilter(source, outputs.CreateImage(OutputPort), diameter, sigmaColor, sigmaSpace);
    }
}

/// <summary>
/// Convolution with a kernel typed by the user (Cv2.Filter2D): every output pixel is the weighted sum
/// of its neighbourhood, with the weights taken from the kernel.
/// </summary>
[Node("filter.convolution", "Convolution (kernel)", Category = "Filters",
    Description = "Filter2D with your own kernel: sharpen, box blur, emboss, edge detectors... One row per line.")]
public sealed class ConvolutionNode : Node
{
    public const string InputPort = "in";
    public const string OutputPort = "out";

    public ConvolutionNode()
    {
        AddInput(InputPort, "Image", PortType.Image);
        AddOutput(OutputPort, "Result", PortType.GrayImage, typeFrom: [InputPort]);
    }

    /// <summary>The weights, one row per line. Default: sharpening (centre 5, the 4 neighbours -1).</summary>
    [Param("Kernel", Kind = ParamKind.Kernel,
        Description = "Weights, one row per line (or rows separated by ';'). Both sizes odd, e.g. 3 x 3, 1 x 5.")]
    public string Kernel
    {
        get => _kernel;
        set => SetParameter(ref _kernel, value);
    }
    private string _kernel = " 0 -1  0\n-1  5 -1\n 0 -1  0";

    [Param("Normalize", Description = "Divide by the sum of the weights (when it is not 0), e.g. all 1s = mean filter.")]
    public bool Normalize
    {
        get => _normalize;
        set => SetParameter(ref _normalize, value);
    }
    private bool _normalize;

    [Param("Offset", Min = -255, Max = 255,
        Description = "Added to every result. 128 shows negative responses (edges, emboss) as darker than gray.")]
    public int Offset
    {
        get => _offset;
        set => SetParameter(ref _offset, value);
    }
    private int _offset;

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        double[,] weights = KernelText.Parse(Kernel, "Kernel");
        int rows = weights.GetLength(0), columns = weights.GetLength(1);

        double scale = 1;
        if (Normalize)
        {
            double sum = weights.Cast<double>().Sum();
            scale = sum != 0 ? 1 / sum : 1; // sum 0 (edge kernels): nothing sensible to divide by
        }

        // The kernel as a small float Mat. CV_64F would also work; 32-bit is what OpenCV uses internally.
        using var kernel = new Mat(rows, columns, MatType.CV_32FC1);
        kernel.SetArray(weights.Cast<double>().Select(w => (float)(w * scale)).ToArray());

        // ddepth -1: result has the same type as the source (8-bit), values are SATURATED to 0..255 -
        // a negative edge response becomes 0, unless Offset lifts it. delta = Offset is added after the sum.
        // NOTE: Filter2D computes CORRELATION (the kernel is not flipped). For symmetric kernels there is no
        // difference; for an asymmetric one (e.g. "1 0 -1") the response has the opposite sign than with
        // a mathematical convolution.
        Cv2.Filter2D(inputs.GetImage(InputPort), outputs.CreateImage(OutputPort), -1, kernel, delta: Offset);
    }
}
