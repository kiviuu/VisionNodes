using OpenCvSharp;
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

    // ---- Otsu (OpenCV) ----

    [Fact]
    public void Otsu_TwoLevelImage_SeparatesLevelsAndReportsThreshold()
    {
        // Half 50, half 200: every t from 50 to 199 separates them equally well; OpenCV takes the first.
        byte[] values = Enumerable.Repeat((byte)50, 50).Concat(Enumerable.Repeat((byte)200, 50)).ToArray();
        using Mat image = GrayFrom(10, 10, values);
        var node = new OtsuThresholdNode();

        using EvaluationCache cache = Run(node, image, PortType.GrayImage);

        Assert.Equal(50, cache.GetNumber(node.Id, OtsuThresholdNode.ThresholdPort));
        Assert.Equal(50, Cv2.CountNonZero(cache.GetImage(node.Id, ThresholdNodeBase.MaskPort)!));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(42)]
    public void Otsu_NoisyBimodal_ThresholdLiesBetweenTheTwoObjects(int seed)
    {
        using Mat image = NoisyBimodal(seed);
        var node = new OtsuThresholdNode();

        using EvaluationCache cache = Run(node, image, PortType.GrayImage);

        Assert.InRange(cache.GetNumber(node.Id, OtsuThresholdNode.ThresholdPort)!.Value, 70, 170);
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
