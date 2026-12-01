using OpenCvSharp;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.Edges;
using static VisionNodes.Core.Tests.Nodes.NodeHarness;

namespace VisionNodes.Core.Tests.Nodes;

public class EdgeNodesTests
{
    /// <summary>Black left half, white right half: a vertical edge between columns 9 and 10.</summary>
    private static Mat VerticalStep()
    {
        var image = new Mat(20, 20, MatType.CV_8UC1, Scalar.All(0));
        Cv2.Rectangle(image, new Rect(10, 0, 10, 20), Scalar.All(255), thickness: -1);
        return image;
    }

    /// <summary>Brightness grows by 10 per column: a constant slope of 10 levels per pixel.</summary>
    private static Mat Ramp()
    {
        var values = new byte[20 * 20];
        for (int i = 0; i < values.Length; i++)
        {
            values[i] = (byte)(i % 20 * 10);
        }
        return GrayFrom(20, 20, values);
    }

    private static Mat Output(EvaluationCache cache, Node node) => cache.GetImage(node.Id, "out")!;

    // ---- Sobel ----

    [Fact]
    public void Sobel_VerticalEdge_ShowsInXNotInY()
    {
        using Mat step = VerticalStep();
        var x = new SobelNode { Output = GradientOutput.X, Gain = 2 };
        var y = new SobelNode { Output = GradientOutput.Y, Gain = 2 };

        using EvaluationCache xCache = Run(x, step, PortType.GrayImage);
        using EvaluationCache yCache = Run(y, step, PortType.GrayImage);

        // Normalized 3 x 3: a 0 -> 255 step gives 127.5, Gain 2 -> exactly white at the edge.
        Assert.Equal(255, Output(xCache, x).At<byte>(10, 9));
        Assert.Equal(0, Output(xCache, x).At<byte>(10, 3)); // flat area
        Assert.Equal(0, Cv2.CountNonZero(Output(yCache, y)));
    }

    [Theory]
    [InlineData(DerivativeKernel.Size3x3)]
    [InlineData(DerivativeKernel.Size5x5)]
    [InlineData(DerivativeKernel.Size7x7)]
    [InlineData(DerivativeKernel.Scharr3x3)]
    public void Sobel_IsNormalized_EveryKernelMeasuresTheSameSlope(DerivativeKernel kernel)
    {
        // Without normalization Sobel 7 x 7 would give a value many times bigger than 3 x 3.
        using Mat ramp = Ramp();
        var node = new SobelNode { Output = GradientOutput.Magnitude, Kernel = kernel, Gain = 1 };

        using EvaluationCache cache = Run(node, ramp, PortType.GrayImage);

        Assert.Equal(10, Output(cache, node).At<byte>(10, 10)); // 10 levels per pixel
    }

    // ---- Laplacian ----

    [Fact]
    public void Laplacian_ClassicKernel_IsTheCross()
    {
        // One bright point: the response IS the kernel [0 1 0; 1 -4 1; 0 1 0] times 40 (absolute values).
        using var image = new Mat(9, 9, MatType.CV_8UC1, Scalar.All(0));
        image.Set(4, 4, (byte)40);
        var node = new LaplacianNode { Kernel = LaplacianKernel.Size3x3, Gain = 1 };

        using EvaluationCache cache = Run(node, image, PortType.GrayImage);
        Mat result = Output(cache, node);

        Assert.Equal(160, result.At<byte>(4, 4)); // |-4 * 40|
        Assert.Equal(40, result.At<byte>(3, 4));  // 4-neighbour
        Assert.Equal(0, result.At<byte>(3, 3));   // diagonal: 0 in the cross
    }

    [Theory]
    [InlineData(LaplacianKernel.Size3x3)]
    [InlineData(LaplacianKernel.Smoothed3x3)]
    [InlineData(LaplacianKernel.Smoothed5x5)]
    public void Laplacian_OfALinearRamp_IsZero(LaplacianKernel kernel)
    {
        // Second derivative of a constant slope is 0: a ramp has no "edge".
        using Mat ramp = Ramp();
        var node = new LaplacianNode { Kernel = kernel, Gain = 8 };

        using EvaluationCache cache = Run(node, ramp, PortType.GrayImage);

        Assert.Equal(0, Output(cache, node).At<byte>(10, 10));
    }

    // ---- Canny ----

    [Fact]
    public void Canny_Step_GivesAThinLineAtTheEdge()
    {
        using Mat step = VerticalStep();
        var node = new CannyNode();

        using EvaluationCache cache = Run(node, step, PortType.GrayImage);
        Mat edges = Output(cache, node);

        Assert.All(Pixels(edges), p => Assert.True(p is 0 or 255));
        // One pixel per row, all in the two columns at the step.
        using Mat edgeColumns = edges.ColRange(9, 11);
        Assert.Equal(Cv2.CountNonZero(edges), Cv2.CountNonZero(edgeColumns));
        Assert.InRange(Cv2.CountNonZero(edges), 18, 20);
    }

    [Fact]
    public void Canny_SwappedThresholds_GiveTheSameResult()
    {
        using Mat image = NoisyBimodal(seed: 5, size: 40);
        var normal = new CannyNode { LowThreshold = 100, HighThreshold = 300 };
        var swapped = new CannyNode { LowThreshold = 300, HighThreshold = 100 };

        using EvaluationCache normalCache = Run(normal, image, PortType.GrayImage);
        using EvaluationCache swappedCache = Run(swapped, image, PortType.GrayImage);

        Assert.Equal(Pixels(Output(normalCache, normal)), Pixels(Output(swappedCache, swapped)));
    }
}
