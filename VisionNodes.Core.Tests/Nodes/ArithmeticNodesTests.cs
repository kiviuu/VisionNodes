using OpenCvSharp;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.Arithmetic;
using static VisionNodes.Core.Tests.Nodes.NodeHarness;

namespace VisionNodes.Core.Tests.Nodes;

public class ArithmeticNodesTests
{
    private static Mat Row(params byte[] values) => GrayFrom(1, values.Length, values);

    private static byte[] RunArithmetic(ArithmeticOperation operation, Mat a, Mat b, double weight = 0.5)
    {
        var node = new ArithmeticNode { Operation = operation, Weight = weight };
        using EvaluationCache cache = Run(node,
            (ArithmeticNode.InputA, a, PortType.GrayImage), (ArithmeticNode.InputB, b, PortType.GrayImage));
        return Pixels(cache.GetImage(node.Id, ArithmeticNode.OutputPort)!);
    }

    // ---- arithmetic ----

    [Theory]
    [InlineData(ArithmeticOperation.Add, new byte[] { 150, 255, 100 })]       // 200 + 100 saturates at 255
    [InlineData(ArithmeticOperation.Subtract, new byte[] { 50, 100, 0 })]     // 0 - 100 saturates at 0
    [InlineData(ArithmeticOperation.Difference, new byte[] { 50, 100, 100 })]
    [InlineData(ArithmeticOperation.Multiply, new byte[] { 20, 78, 0 })]      // 100 * 50 / 255 = 19.6 -> 20
    [InlineData(ArithmeticOperation.Blend, new byte[] { 75, 150, 50 })]
    [InlineData(ArithmeticOperation.Minimum, new byte[] { 50, 100, 0 })]
    [InlineData(ArithmeticOperation.Maximum, new byte[] { 100, 200, 100 })]
    public void Operations_PixelByPixel(ArithmeticOperation operation, byte[] expected)
    {
        using Mat a = Row(100, 200, 0);
        using Mat b = Row(50, 100, 100);

        byte[] actual = RunArithmetic(operation, a, b);

        // Multiply and Blend scale by a fraction (1/255, 0.5). OpenCV does that in float, with SIMD code that
        // differs per CPU - SSE/AVX on x64, NEON on ARM - and the rounding is not identical: 19.6 became 20
        // on Windows and Linux but 19 on Apple Silicon (seen in CI). One gray level is not an error, so these
        // two operations get a tolerance of 1; the integer operations must stay exact everywhere.
        int tolerance = operation is ArithmeticOperation.Multiply or ArithmeticOperation.Blend ? 1 : 0;
        Assert.Equal(expected.Length, actual.Length);
        Assert.True(expected.Zip(actual).All(pair => Math.Abs(pair.First - pair.Second) <= tolerance),
            $"Expected [{string.Join(", ", expected)}] (±{tolerance}), got [{string.Join(", ", actual)}]");
    }

    [Fact]
    public void Multiply_With255_KeepsTheOtherImage()
    {
        using Mat a = Row(10, 128, 255);
        using Mat white = Row(255, 255, 255);

        Assert.Equal(new byte[] { 10, 128, 255 }, RunArithmetic(ArithmeticOperation.Multiply, a, white));
    }

    [Fact]
    public void GrayAndColour_GiveColour()
    {
        using var gray = new Mat(4, 4, MatType.CV_8UC1, Scalar.All(100));
        using var colour = new Mat(4, 4, MatType.CV_8UC3, new Scalar(10, 20, 30));
        var node = new ArithmeticNode { Operation = ArithmeticOperation.Add };

        using EvaluationCache cache = Run(node,
            (ArithmeticNode.InputA, gray, PortType.GrayImage), (ArithmeticNode.InputB, colour, PortType.Image));
        Mat result = cache.GetImage(node.Id, ArithmeticNode.OutputPort)!;

        // Gray 100 was converted to (100, 100, 100) first.
        Assert.Equal(new Vec3b(110, 120, 130), result.At<Vec3b>(1, 1));
    }

    [Fact]
    public void DifferentSizes_FailWithReadableMessage()
    {
        using var small = new Mat(4, 4, MatType.CV_8UC1, Scalar.All(0));
        using var big = new Mat(8, 6, MatType.CV_8UC1, Scalar.All(0));
        var node = new ArithmeticNode();

        using EvaluationCache cache = RunUnchecked(node,
            (ArithmeticNode.InputA, small, PortType.GrayImage), (ArithmeticNode.InputB, big, PortType.GrayImage));
        NodeOutcome? outcome = cache.GetOutcome(node.Id);

        Assert.Equal(NodeStatus.Failed, outcome?.Status);
        Assert.Contains("4 x 4", outcome?.Message);
        Assert.Contains("6 x 8", outcome?.Message); // width x height
    }

    // ---- mask logic ----

    [Theory]
    [InlineData(MaskLogicOperation.And, new byte[] { 0, 0, 0, 255 })]
    [InlineData(MaskLogicOperation.Or, new byte[] { 0, 255, 255, 255 })]
    [InlineData(MaskLogicOperation.Xor, new byte[] { 0, 255, 255, 0 })]
    [InlineData(MaskLogicOperation.AndNot, new byte[] { 0, 0, 255, 0 })]
    public void MaskLogic_TruthTable(MaskLogicOperation operation, byte[] expected)
    {
        // The four combinations (A, B): (0,0) (0,1) (1,0) (1,1).
        using Mat a = Row(0, 0, 255, 255);
        using Mat b = Row(0, 255, 0, 255);
        var node = new MaskLogicNode { Operation = operation };

        using EvaluationCache cache = Run(node,
            (MaskLogicNode.InputA, a, PortType.BinaryMask), (MaskLogicNode.InputB, b, PortType.BinaryMask));

        Assert.Equal(expected, Pixels(cache.GetImage(node.Id, MaskLogicNode.OutputPort)!));
    }

    // ---- invert, apply mask ----

    [Fact]
    public void Invert_Is255MinusValue()
    {
        using Mat image = Row(0, 3, 128, 255);
        var node = new InvertNode();

        using EvaluationCache cache = Run(node, image, PortType.GrayImage);

        Assert.Equal(new byte[] { 255, 252, 127, 0 }, Pixels(cache.GetImage(node.Id, InvertNode.OutputPort)!));
    }

    [Theory]
    [InlineData(MaskBackground.Black, 0)]
    [InlineData(MaskBackground.White, 255)]
    public void ApplyMask_KeepsPixelsUnderTheMask(MaskBackground background, byte outside)
    {
        using Mat image = Row(10, 20, 30, 40);
        using Mat mask = Row(255, 0, 255, 0);
        var node = new ApplyMaskNode { Background = background };

        using EvaluationCache cache = Run(node,
            (ApplyMaskNode.ImagePort, image, PortType.GrayImage), (ApplyMaskNode.MaskPort, mask, PortType.BinaryMask));

        Assert.Equal(new byte[] { 10, outside, 30, outside }, Pixels(cache.GetImage(node.Id, ApplyMaskNode.OutputPort)!));
    }
}
