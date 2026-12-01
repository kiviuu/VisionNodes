using OpenCvSharp;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.Filters;
using static VisionNodes.Core.Tests.Nodes.NodeHarness;

namespace VisionNodes.Core.Tests.Nodes;

public class FilterNodesTests
{
    /// <summary>Left half 0, right half <paramref name="right"/>: a vertical step edge between columns 9 and 10.</summary>
    private static Mat Step(byte right = 200, int size = 20)
    {
        var image = new Mat(size, size, MatType.CV_8UC1, Scalar.All(0));
        Cv2.Rectangle(image, new Rect(size / 2, 0, size / 2, size), Scalar.All(right), thickness: -1);
        return image;
    }

    private static Mat Output(EvaluationCache cache, Node node) => cache.GetImage(node.Id, "out")!;

    // ---- median ----

    [Fact]
    public void Median_RemovesIsolatedSpecks_AndKeepsTheMaskBinary()
    {
        using var mask = new Mat(20, 20, MatType.CV_8UC1, Scalar.All(0));
        Cv2.Rectangle(mask, new Rect(5, 5, 10, 10), Scalar.All(255), thickness: -1);
        mask.Set(1, 1, (byte)255);  // salt in the background
        mask.Set(10, 10, (byte)0);  // pepper inside the object
        var node = new MedianBlurNode { Radius = 1 };

        using EvaluationCache cache = Run(node, mask, PortType.BinaryMask);
        Mat result = Output(cache, node);

        Assert.Equal(0, result.At<byte>(1, 1));
        Assert.Equal(255, result.At<byte>(10, 10));
        Assert.All(Pixels(result), p => Assert.True(p is 0 or 255)); // still a valid mask
    }

    // ---- bilateral ----

    [Fact]
    public void Bilateral_KeepsAStrongEdge_WhereGaussianBlursIt()
    {
        using Mat step = Step(200);
        var bilateral = new BilateralFilterNode { SigmaColor = 20, SigmaSpace = 3 };
        var gaussian = new GaussianBlurNode { Sigma = 3 };

        using EvaluationCache bilateralCache = Run(bilateral, step, PortType.GrayImage);
        using EvaluationCache gaussianCache = Run(gaussian, step, PortType.GrayImage);

        // The pixel right next to the edge: 200 on the step. A difference of 200 is far beyond Sigma color,
        // so the dark side gets (almost) no weight.
        Assert.InRange(Output(bilateralCache, bilateral).At<byte>(10, 10), 195, 200);
        Assert.InRange(Output(gaussianCache, gaussian).At<byte>(10, 10), 0, 150);
    }

    // ---- convolution: the kernel text ----

    [Theory]
    [InlineData("0 0 0\n0 1 0\n0 0 0")]        // one row per line
    [InlineData("0 0 0; 0 1 0; 0 0 0")]        // MATLAB style
    [InlineData("[0, 0, 0; 0, 1, 0; 0, 0, 0]")] // with brackets and commas
    [InlineData("0 0 0 0 1 0 0 0 0")]          // one line with 9 values = 3 x 3
    [InlineData("1")]                          // 1 x 1
    public void Convolution_IdentityKernel_InAnyNotation_ReturnsTheImage(string kernel)
    {
        using Mat image = NoisyBimodal(seed: 1, size: 16);
        var node = new ConvolutionNode { Kernel = kernel };

        using EvaluationCache cache = Run(node, image, PortType.GrayImage);

        Assert.Equal(Pixels(image), Pixels(Output(cache, node)));
    }

    [Fact]
    public void Convolution_OnesWithNormalize_IsTheMeanFilter()
    {
        using Mat image = NoisyBimodal(seed: 2, size: 16);
        using var expected = new Mat();
        Cv2.Blur(image, expected, new Size(3, 3)); // OpenCV's own box (mean) filter
        var node = new ConvolutionNode { Kernel = "1 1 1\n1 1 1\n1 1 1", Normalize = true };

        using EvaluationCache cache = Run(node, image, PortType.GrayImage);

        Assert.Equal(Pixels(expected), Pixels(Output(cache, node)));
    }

    [Fact]
    public void Convolution_RectangularKernelAndOffset()
    {
        // "-1 0 1" (1 x 3): right neighbour minus left neighbour. Offset 128 makes 0 visible as gray.
        using Mat step = Step(100);
        var node = new ConvolutionNode { Kernel = "-1 0 1", Offset = 128 };

        using EvaluationCache cache = Run(node, step, PortType.GrayImage);
        Mat result = Output(cache, node);

        Assert.Equal(128, result.At<byte>(5, 2));   // flat area: no change
        Assert.Equal(228, result.At<byte>(5, 9));   // left of the edge: 100 - 0 + 128
    }

    [Theory]
    [InlineData("1 2\n3 4", "odd")]         // 2 x 2 has no centre
    [InlineData("1 2 3\n4 5", "same number")]
    [InlineData("1 x 3", "not a number")]
    [InlineData("   ", "empty")]
    public void Convolution_InvalidKernel_FailsWithReadableMessage(string kernel, string expectedText)
    {
        using Mat image = Step();
        var node = new ConvolutionNode { Kernel = kernel };

        using EvaluationCache cache = RunUnchecked(node, ("in", image, PortType.GrayImage));
        NodeOutcome? outcome = cache.GetOutcome(node.Id);

        Assert.Equal(NodeStatus.Failed, outcome?.Status);
        Assert.Contains(expectedText, outcome?.Message);
    }

    [Theory]
    [InlineData(PortType.Image, PortType.Image)]
    [InlineData(PortType.BinaryMask, PortType.GrayImage)] // averaging creates in-between values
    public void Bilateral_And_Convolution_FollowTheirInput(PortType incoming, PortType expected)
    {
        Assert.Equal(expected, OutputTypeWith(new BilateralFilterNode(), incoming));
        Assert.Equal(expected, OutputTypeWith(new ConvolutionNode(), incoming));
    }

    [Fact]
    public void Median_OfAMask_IsAMask()
    {
        Assert.Equal(PortType.BinaryMask, OutputTypeWith(new MedianBlurNode(), PortType.BinaryMask));
    }

    private sealed class TypedSource : Node
    {
        public TypedSource(PortType type) => AddOutput("out", "Out", type);

        protected override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private static PortType OutputTypeWith(Node node, PortType incoming)
    {
        var graph = new Graph();
        var source = graph.AddNode(new TypedSource(incoming));
        graph.AddNode(node);
        graph.Connect(source.Id, "out", node.Id, "in");
        return graph.GetOutputType(node.Id, "out");
    }
}
