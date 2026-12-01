using OpenCvSharp;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;

namespace VisionNodes.Core.Nodes.Edges;

/// <summary>Which derivative of the image the Sobel node shows.</summary>
public enum GradientOutput
{
    /// <summary>Edge strength in any direction: sqrt(dx^2 + dy^2).</summary>
    Magnitude,

    /// <summary>|d/dx|: changes from left to right, i.e. VERTICAL edges.</summary>
    X,

    /// <summary>|d/dy|: changes from top to bottom, i.e. HORIZONTAL edges.</summary>
    Y
}

/// <summary>Size of the derivative kernel.</summary>
public enum DerivativeKernel
{
    /// <summary>3 x 3: [-1 0 1] across, [1 2 1] along the edge. Sharp, sensitive to noise.</summary>
    Size3x3,

    /// <summary>5 x 5: the same idea with more smoothing along the edge.</summary>
    Size5x5,

    /// <summary>7 x 7: even more smoothing; responds to wider, softer edges.</summary>
    Size7x7,

    /// <summary>Scharr 3 x 3: [3 10 3] smoothing - more accurate edge direction than Sobel 3 x 3.</summary>
    Scharr3x3
}

/// <summary>Shared code of the derivative nodes (Sobel, Laplacian).</summary>
internal static class Derivatives
{
    // OpenCV's FILTER_SCHARR: passed instead of a kernel size, it selects the Scharr kernel.
    private const int Scharr = -1;

    public static int ToKernelSize(DerivativeKernel kernel) => kernel switch
    {
        DerivativeKernel.Size3x3 => 3,
        DerivativeKernel.Size5x5 => 5,
        DerivativeKernel.Size7x7 => 7,
        DerivativeKernel.Scharr3x3 => Scharr,
        _ => throw new ArgumentOutOfRangeException(nameof(kernel), kernel, null)
    };

    /// <summary>
    /// The derivative d^(dx+dy) / dx^dx dy^dy of the image as a 32-bit float Mat, with a NORMALIZED kernel.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This is exactly what Cv2.Sobel does inside (a separable filter: one 1-D kernel along x, one along y),
    /// with one difference: GetDerivKernels(normalize: true) divides the kernels by the sum of their weights.
    /// Without that, Sobel 7 x 7 gives values about 20x bigger than 3 x 3 and every change of the kernel size
    /// would need a different Gain. Normalized, the result is the real slope in intensity levels per pixel:
    /// a linear ramp gives the same value with every kernel size. A sharp black-to-white step (0 -> 255)
    /// gives 127.5 with 3 x 3 and somewhat less with bigger kernels, which spread the step out.
    /// </para>
    /// <para>
    /// Float output (CV_32F): derivatives are negative on falling edges and can exceed 255, so they do not
    /// fit into 8 bits. Converting to a displayable 8-bit image is the caller's job.
    /// </para>
    /// </remarks>
    public static void Compute(Mat source, Mat destination, int dx, int dy, int kernelSize)
    {
        using var kernelX = new Mat();
        using var kernelY = new Mat();
        Cv2.GetDerivKernels(kernelX, kernelY, dx, dy, kernelSize, normalize: true, ktype: MatType.CV_32F);
        Cv2.SepFilter2D(source, destination, MatType.CV_32F, kernelX, kernelY);
    }
}

[Node("edges.sobel", "Sobel", Category = "Edges",
    Description = "First derivative: edge strength (magnitude) or the horizontal / vertical change.")]
public sealed class SobelNode : Node
{
    public const string InputPort = "in";
    public const string OutputPort = "out";

    public SobelNode()
    {
        AddInput(InputPort, "Gray", PortType.GrayImage);
        AddOutput(OutputPort, "Edges", PortType.GrayImage);
    }

    [Param("Output")]
    public GradientOutput Output
    {
        get => _output;
        set => SetParameter(ref _output, value);
    }
    private GradientOutput _output = GradientOutput.Magnitude;

    [Param("Kernel")]
    public DerivativeKernel Kernel
    {
        get => _kernel;
        set => SetParameter(ref _kernel, value);
    }
    private DerivativeKernel _kernel = DerivativeKernel.Size3x3;

    [Param("Gain", Min = 0.25, Max = 64, Logarithmic = true,
        Description = "Brightness of the result. 1 = slope in levels per pixel; at 2 a sharp black-to-white edge (3 x 3) is white.")]
    public double Gain
    {
        get => _gain;
        set => SetParameter(ref _gain, value);
    }
    private double _gain = 4;

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        GradientOutput output = Output;
        double gain = Gain;
        int kernelSize = Derivatives.ToKernelSize(Kernel);
        if (!(gain > 0))
        {
            throw new ArgumentOutOfRangeException(nameof(Gain), gain, "Gain must be greater than 0.");
        }

        Mat source = inputs.GetImage(InputPort);
        Mat result = outputs.CreateImage(OutputPort);

        if (output == GradientOutput.Magnitude)
        {
            using var dx = new Mat();
            using var dy = new Mat();
            using var magnitude = new Mat();
            Derivatives.Compute(source, dx, 1, 0, kernelSize);
            Derivatives.Compute(source, dy, 0, 1, kernelSize);
            Cv2.Magnitude(dx, dy, magnitude); // sqrt(dx^2 + dy^2), pixel by pixel
            // ConvertTo to 8-bit multiplies by gain, ROUNDS and SATURATES (values above 255 become 255).
            magnitude.ConvertTo(result, MatType.CV_8U, gain);
        }
        else
        {
            using var derivative = new Mat();
            Derivatives.Compute(source, derivative, output == GradientOutput.X ? 1 : 0, output == GradientOutput.Y ? 1 : 0,
                kernelSize);
            // |value * gain|, saturated to 8 bits: rising and falling edges both show up bright.
            Cv2.ConvertScaleAbs(derivative, result, gain);
        }
    }
}

[Node("edges.laplacian", "Laplacian", Category = "Edges",
    Description = "Second derivative (d2/dx2 + d2/dy2): responds to edges, lines and points in every direction.")]
public sealed class LaplacianNode : Node
{
    public const string InputPort = "in";
    public const string OutputPort = "out";

    public LaplacianNode()
    {
        AddInput(InputPort, "Gray", PortType.GrayImage);
        AddOutput(OutputPort, "Edges", PortType.GrayImage);
    }

    /// <summary>Scharr has no second derivative, so this node offers the Sobel sizes only.</summary>
    [Param("Kernel", Description = "3 x 3 is the classic [0 1 0; 1 -4 1; 0 1 0]; bigger kernels smooth more.")]
    public LaplacianKernel Kernel
    {
        get => _kernel;
        set => SetParameter(ref _kernel, value);
    }
    private LaplacianKernel _kernel = LaplacianKernel.Size3x3;

    [Param("Gain", Min = 0.25, Max = 64, Logarithmic = true, Description = "Brightness of the result.")]
    public double Gain
    {
        get => _gain;
        set => SetParameter(ref _gain, value);
    }
    private double _gain = 2;

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        double gain = Gain;
        if (!(gain > 0))
        {
            throw new ArgumentOutOfRangeException(nameof(Gain), gain, "Gain must be greater than 0.");
        }

        // Kernel size 1 is OpenCV's name for the classic 3 x 3 cross: second difference [1 -2 1] in x
        // plus the same in y, with no smoothing. 3, 5, 7 add smoothing along the other axis.
        int kernelSize = Kernel switch
        {
            LaplacianKernel.Size3x3 => 1,
            LaplacianKernel.Smoothed3x3 => 3,
            LaplacianKernel.Smoothed5x5 => 5,
            _ => throw new ArgumentOutOfRangeException(nameof(Kernel), Kernel, null)
        };

        Mat source = inputs.GetImage(InputPort);

        // Laplacian = d2/dx2 + d2/dy2. Cv2.Laplacian computes the same sum, but without normalized kernels
        // (see Derivatives.Compute) - its 5 x 5 values would be about 16x bigger than the 3 x 3 cross.
        using var dxx = new Mat();
        using var dyy = new Mat();
        Derivatives.Compute(source, dxx, 2, 0, kernelSize);
        Derivatives.Compute(source, dyy, 0, 2, kernelSize);
        Cv2.Add(dxx, dyy, dxx); // in place: dxx = dxx + dyy

        // The Laplacian is positive on the dark side of an edge and negative on the bright side; the
        // absolute value shows both. (The EDGE itself lies at the zero crossing between them.)
        Cv2.ConvertScaleAbs(dxx, outputs.CreateImage(OutputPort), gain);
    }
}

/// <summary>Kernels of the Laplacian node.</summary>
public enum LaplacianKernel
{
    /// <summary>[0 1 0; 1 -4 1; 0 1 0]: the classic, unsmoothed Laplacian.</summary>
    Size3x3,

    /// <summary>3 x 3 with smoothing ([1 -2 1] across, [1 2 1] along).</summary>
    Smoothed3x3,

    /// <summary>5 x 5 with more smoothing: less noise, thicker responses.</summary>
    Smoothed5x5
}

[Node("edges.canny", "Canny", Category = "Edges",
    Description = "Thin, connected edge lines: gradient, non-maximum suppression and hysteresis thresholding.")]
public sealed class CannyNode : Node
{
    public const string InputPort = "in";
    public const string OutputPort = "out";

    public CannyNode()
    {
        AddInput(InputPort, "Gray", PortType.GrayImage);
        AddOutput(OutputPort, "Edges", PortType.BinaryMask); // 0 / 255: edge or not
    }

    // Logarithmic: useful thresholds go from ~10 (weak edges) to several hundred.
    [Param("Low threshold", Min = 1, Max = 1000, Logarithmic = true,
        Description = "Weaker gradients are never edges. Between Low and High: an edge only if connected to a strong one.")]
    public double LowThreshold
    {
        get => _lowThreshold;
        set => SetParameter(ref _lowThreshold, value);
    }
    private double _lowThreshold = 50;

    [Param("High threshold", Min = 1, Max = 1000, Logarithmic = true,
        Description = "Gradients above this are always edges (they start the edge lines).")]
    public double HighThreshold
    {
        get => _highThreshold;
        set => SetParameter(ref _highThreshold, value);
    }
    private double _highThreshold = 150;

    [Param("Exact gradient (L2)", Description = "sqrt(dx^2 + dy^2) instead of the faster |dx| + |dy|.")]
    public bool L2Gradient
    {
        get => _l2Gradient;
        set => SetParameter(ref _l2Gradient, value);
    }
    private bool _l2Gradient;

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        // Two independent sliders: Low > High is easy to set and would only swap their roles, so - as in
        // Histogram adjust - they are treated as the two ends of a range.
        double low = Math.Min(LowThreshold, HighThreshold), high = Math.Max(LowThreshold, HighThreshold);

        // Canny = Sobel 3 x 3 gradient (NOT normalized: a black-to-white step gives about 1000 with L1) ->
        // keep only local maxima across the edge (1-pixel-wide lines) -> hysteresis: pixels above High
        // are edges, pixels above Low are edges if connected to such a pixel.
        Cv2.Canny(inputs.GetImage(InputPort), outputs.CreateImage(OutputPort), low, high, 3, L2Gradient);
    }
}
