using OpenCvSharp;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.Intensity;
using static VisionNodes.Core.Tests.Nodes.NodeHarness;

namespace VisionNodes.Core.Tests.Nodes;

public class PointOperationsTests
{
    /// <summary>A 1 x N gray image holding exactly the given values: one test pixel per value.</summary>
    private static Mat Row(params byte[] values) => GrayFrom(1, values.Length, values);

    /// <summary>Runs a point operation on a row of gray values and returns the output values.</summary>
    private static byte[] Apply(Node node, params byte[] values)
    {
        using Mat input = Row(values);
        using EvaluationCache cache = Run(node, input, PortType.GrayImage);
        return Pixels(cache.GetImage(node.Id, LookupTableNode.OutputPort)!);
    }

    [Fact]
    public void BrightnessContrast_PivotsAround128_AndSaturates()
    {
        var node = new BrightnessContrastNode { Contrast = 2, Brightness = 10 };

        // 2 * (100 - 128) + 128 + 10 = 82;   2 * (250 - 128) + 138 = 382 -> 255;   2 * (10 - 128) + 138 = -98 -> 0
        Assert.Equal(new byte[] { 82, 138, 255, 0 }, Apply(node, 100, 128, 250, 10));
    }

    [Fact]
    public void BrightnessContrast_OnColour_ChangesEveryChannel()
    {
        var node = new BrightnessContrastNode { Contrast = 1, Brightness = 20 };
        using var input = new Mat(2, 2, MatType.CV_8UC3, new Scalar(10, 100, 250));

        using EvaluationCache cache = Run(node, input, PortType.Image);

        Mat result = cache.GetImage(node.Id, BrightnessContrastNode.OutputPort)!;
        Assert.Equal(MatType.CV_8UC3, result.Type());
        Assert.Equal(new Vec3b(30, 120, 255), result.At<Vec3b>(0, 0));
    }

    [Fact]
    public void Gamma_BrightensMidTones_KeepsBlackAndWhite()
    {
        // 255 * (64 / 255)^0.5 = 127.75 -> 128
        Assert.Equal(new byte[] { 0, 128, 255 }, Apply(new GammaNode { Gamma = 0.5 }, 0, 64, 255));
        Assert.Equal(new byte[] { 0, 64, 255 }, Apply(new GammaNode { Gamma = 1 }, 0, 64, 255)); // identity
    }

    [Fact]
    public void Log_And_Exponential_KeepTheEnds_AndBendTheMiddle()
    {
        // c = 255 / ln 256 = 45.99;  c * ln(1 + 3) = 63.75 -> 64;  e^(64 / c) - 1 = 3.02 -> 3
        Assert.Equal(new byte[] { 0, 64, 255 }, Apply(new LogTransformNode { Direction = LogDirection.Log }, 0, 3, 255));
        Assert.Equal(new byte[] { 0, 3, 255 }, Apply(new LogTransformNode { Direction = LogDirection.Exponential }, 0, 64, 255));
    }

    [Fact]
    public void ToneCurve_InterpolatesBetweenPoints_AndIsFlatOutside()
    {
        var node = new ToneCurveNode { Points = "20:0, 100:200; 200:255" };

        // 10: before the first point -> 0;  60: halfway 20..100 -> 100;  150: halfway 100..200 -> 227.5 -> 228
        Assert.Equal(new byte[] { 0, 100, 200, 228, 255 }, Apply(node, 10, 60, 100, 150, 230));
    }

    [Theory]
    [InlineData("0:0")]               // one point is not a curve
    [InlineData("0:0, 100")]          // not a pair
    [InlineData("0:0, 300:255")]      // out of range
    [InlineData("0:0, 100:50, 90:60")] // inputs going back
    public void ToneCurve_ReportsInvalidPoints(string points)
    {
        var node = new ToneCurveNode { Points = points };
        using Mat input = Row(1, 2, 3);

        using EvaluationCache cache = RunUnchecked(node, ("in", input, PortType.GrayImage));

        NodeOutcome outcome = cache.GetOutcome(node.Id)!;
        Assert.Equal(NodeStatus.Failed, outcome.Status);
        Assert.StartsWith("Points", outcome.Message);
    }

    [Fact]
    public void Posterize_MapsBandsToEvenlySpacedValues()
    {
        // 4 levels: 0..63 -> 0, 64..127 -> 85, 128..191 -> 170, 192..255 -> 255
        Assert.Equal(new byte[] { 0, 0, 85, 170, 255, 255 }, Apply(new PosterizeNode { Levels = 4 }, 0, 63, 64, 128, 192, 255));
    }

    [Fact]
    public void BitPlane_ExtractsOneBit()
    {
        using Mat input = Row(0, 1, 127, 128, 255);

        Assert.Equal(new byte[] { 0, 0, 0, 255, 255 }, BitPlane(7));
        Assert.Equal(new byte[] { 0, 255, 255, 0, 255 }, BitPlane(0));

        byte[] BitPlane(int bit)
        {
            var node = new BitPlaneNode { Bit = bit };
            using EvaluationCache cache = Run(node, input, PortType.GrayImage);
            return Pixels(cache.GetImage(node.Id, BitPlaneNode.OutputPort)!);
        }
    }
}
