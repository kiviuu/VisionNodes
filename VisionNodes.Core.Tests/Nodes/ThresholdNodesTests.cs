using OpenCvSharp;
using VisionNodes.Core.Algorithms;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.Thresholding;
using static VisionNodes.Core.Tests.Nodes.NodeHarness; // call Run(...), Pixels(...) without the class name

namespace VisionNodes.Core.Tests.Nodes;

public class ThresholdNodesTests
{
    /// <summary>1 x 256 image with values 0, 1, 2, ..., 255.</summary>
    private static Mat Ramp() => GrayFrom(1, 256, Enumerable.Range(0, 256).Select(i => (byte)i).ToArray());

    [Fact]
    public void Fixed_ForegroundIsStrictlyAboveThreshold()
    {
        using Mat ramp = Ramp();
        var node = new FixedThresholdNode { Threshold = 127 };

        // The evaluator runs a snapshot COPY of the node, but copies keep the id,
        // so results are looked up with the id of the instance we hold.
        using EvaluationCache cache = Run(node, ramp, PortType.GrayImage);
        byte[] mask = Pixels(cache.GetImage(node.Id, ThresholdNodeBase.MaskPort)!);

        Assert.All(mask[..128], v => Assert.Equal(0, v));   // 0..127
        Assert.All(mask[128..], v => Assert.Equal(255, v)); // 128..255
    }

    [Fact]
    public void Invert_SwapsForegroundAndBackground()
    {
        using Mat ramp = Ramp();
        var node = new FixedThresholdNode { Threshold = 127, Invert = true };

        using EvaluationCache cache = Run(node, ramp, PortType.GrayImage);
        byte[] mask = Pixels(cache.GetImage(node.Id, ThresholdNodeBase.MaskPort)!);

        Assert.Equal(255, mask[0]);
        Assert.Equal(0, mask[255]);
    }

    // ---- Otsu: the algorithm alone (no OpenCV, no graph) ----

    [Fact]
    public void OtsuAlgorithm_TwoEqualPeaks_TakesFirstThresholdOfTheGap()
    {
        // Every t from 50 to 199 separates the peaks perfectly (same variance): the first one wins.
        var histogram = new int[256];
        histogram[50] = 1000;
        histogram[200] = 1000;

        Assert.Equal(50, Otsu.ComputeThreshold(histogram));
    }

    [Fact]
    public void OtsuAlgorithm_SingleValue_ReturnsZero()
    {
        var histogram = new int[256];
        histogram[90] = 500;

        Assert.Equal(0, Otsu.ComputeThreshold(histogram));
    }

    [Fact]
    public void Histogram_OfSubMatrix_CountsOnlyItsPixels()
    {
        // ColRange gives a NON-continuous view: AsSpan alone would return an empty span.
        using Mat image = Ramp();
        using Mat firstTen = image.ColRange(0, 10);
        var histogram = new int[256];

        Histogram.Compute8U(firstTen, histogram);

        Assert.Equal(10, histogram.Sum());
        Assert.Equal(1, histogram[9]);
        Assert.Equal(0, histogram[10]);
    }

    // ---- Otsu: own implementation vs OpenCV ----

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(42)]
    public void CustomOtsu_MatchesOpenCv(int seed)
    {
        using Mat image = NoisyBimodal(seed);
        var openCvNode = new OtsuThresholdNode();
        var customNode = new CustomOtsuThresholdNode();

        using EvaluationCache openCv = Run(openCvNode, image, PortType.GrayImage);
        using EvaluationCache custom = Run(customNode, image, PortType.GrayImage);

        double? expected = openCv.GetNumber(openCvNode.Id, OtsuThresholdNode.ThresholdPort);
        double? actual = custom.GetNumber(customNode.Id, CustomOtsuThresholdNode.ThresholdPort);
        Assert.Equal(expected, actual);
        Assert.InRange(actual!.Value, 70, 170); // and it really lies between the two "objects"

        // Same threshold -> identical masks, pixel for pixel.
        Assert.Equal(Pixels(openCv.GetImage(openCvNode.Id, ThresholdNodeBase.MaskPort)!),
                     Pixels(custom.GetImage(customNode.Id, ThresholdNodeBase.MaskPort)!));
    }

    // ---- adaptive ----

    [Fact]
    public void Adaptive_UniformImageWithPositiveC_IsAllForeground()
    {
        // Threshold per pixel = local mean - C = 100 - 5 = 95; every pixel (100) is above it.
        using var uniform = new Mat(20, 20, MatType.CV_8UC1, Scalar.All(100));
        var node = new AdaptiveThresholdNode { C = 5, BlockRadius = 2 };

        using EvaluationCache cache = Run(node, uniform, PortType.GrayImage);

        Assert.All(Pixels(cache.GetImage(node.Id, ThresholdNodeBase.MaskPort)!), v => Assert.Equal(255, v));
    }

    [Theory]
    [InlineData(AdaptiveMethod.Mean)]
    [InlineData(AdaptiveMethod.Gaussian)]
    public void Adaptive_ProducesOnlyZeroAnd255(AdaptiveMethod method)
    {
        using Mat image = NoisyBimodal(seed: 7);
        var node = new AdaptiveThresholdNode { Method = method };

        using EvaluationCache cache = Run(node, image, PortType.GrayImage);

        Assert.All(Pixels(cache.GetImage(node.Id, ThresholdNodeBase.MaskPort)!), v => Assert.True(v is 0 or 255));
    }
}
