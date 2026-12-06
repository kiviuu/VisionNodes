using OpenCvSharp;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.Noise;

namespace VisionNodes.Core.Tests.Nodes;

public class InpaintNodeTests
{
    /// <summary>A smooth picture: brightness 40 + x, the same in every row - easy to continue across a gap.</summary>
    private static Mat Gradient(int width = 160, int height = 120)
    {
        var image = new Mat(height, width, MatType.CV_8UC1);
        for (int x = 0; x < width; x++)
        {
            using Mat column = image.Col(x); // a header on the image's pixels: writes through
            column.SetTo(Scalar.All(40 + x));
        }
        return image;
    }

    /// <summary>A horizontal scratch, rows 58..61, from x = 20 to 139.</summary>
    private static Mat ScratchMask(Size size)
    {
        var mask = new Mat(size, MatType.CV_8UC1, Scalar.All(0));
        Cv2.Rectangle(mask, new Rect(20, 58, 120, 4), Scalar.All(255), -1);
        return mask;
    }

    /// <summary>image + mask -> Inpaint; a copy of the result (null if the node failed) and its outcome.</summary>
    private static (Mat? Result, NodeOutcome? Outcome) Run(Mat image, PortType imageType, Mat mask, InpaintAlgorithm method)
    {
        var graph = new Graph();
        var source = graph.AddNode(new MatSourceNode(imageType, image));
        var maskSource = graph.AddNode(new MatSourceNode(PortType.BinaryMask, mask));
        var inpaint = graph.AddNode(new InpaintNode { Method = method });
        graph.Connect(source.Id, "out", inpaint.Id, InpaintNode.ImagePort);
        graph.Connect(maskSource.Id, "out", inpaint.Id, InpaintNode.MaskPort);

        using EvaluationCache cache = GraphEvaluator.Evaluate(graph);
        return (cache.GetImage(inpaint.Id, InpaintNode.OutputPort)?.Clone(), cache.GetOutcome(inpaint.Id));
    }

    [Theory]
    [InlineData(InpaintAlgorithm.Telea, 3)]
    [InlineData(InpaintAlgorithm.NavierStokes, 3)]
    [InlineData(InpaintAlgorithm.FsrFast, 3)]
    [InlineData(InpaintAlgorithm.FsrBest, 3)]
    public void Scratch_IsFilledFromTheSurroundings_NothingElseChanges(InpaintAlgorithm method, double tolerance)
    {
        using Mat clean = Gradient();
        using Mat mask = ScratchMask(clean.Size());
        using Mat damaged = clean.Clone();
        damaged.SetTo(Scalar.All(255), mask); // a white scratch

        (Mat? result, NodeOutcome? outcome) = Run(damaged, PortType.GrayImage, mask, method);
        using (result)
        {
            Assert.True(result is not null, outcome?.Message);
            Assert.Equal(MatType.CV_8UC1, result.Type());

            // Outside the mask: exactly the input (FSR rebuilds everything +-1 - the node keeps only the hole).
            using var difference = new Mat();
            Cv2.Absdiff(result, damaged, difference);
            using var outside = new Mat();
            Cv2.BitwiseNot(mask, outside);
            Cv2.MinMaxLoc(difference, out _, out double maxOutside, out _, out _, outside);
            Assert.Equal(0, maxOutside);

            // Inside: the gradient again, not the white scratch.
            Cv2.Absdiff(result, clean, difference);
            double meanError = Cv2.Mean(difference, mask).Val0;
            Assert.True(meanError < tolerance, $"{method}: the fill is {meanError:0.00} gray levels off on average");
        }
    }

    [Fact]
    public void Colour_StaysColour_TransparencyIsDropped()
    {
        using Mat gray = Gradient();
        using var colour = new Mat();
        Cv2.CvtColor(gray, colour, ColorConversionCodes.GRAY2BGRA);
        using Mat mask = ScratchMask(colour.Size());

        (Mat? result, NodeOutcome? outcome) = Run(colour, PortType.Image, mask, InpaintAlgorithm.Telea);
        using (result)
        {
            Assert.True(result is not null, outcome?.Message);
            Assert.Equal(MatType.CV_8UC3, result.Type());
        }
    }

    [Fact]
    public void EmptyMask_ChangesNothing()
    {
        using Mat image = Gradient();
        using var mask = new Mat(image.Size(), MatType.CV_8UC1, Scalar.All(0));

        // FSR especially: without the node's copy under the mask, its +-1 would change the whole picture.
        foreach (InpaintAlgorithm method in Enum.GetValues<InpaintAlgorithm>())
        {
            (Mat? result, NodeOutcome? outcome) = Run(image, PortType.GrayImage, mask, method);
            using (result)
            {
                Assert.True(result is not null, outcome?.Message);
                using var difference = new Mat();
                Cv2.Absdiff(result, image, difference);
                Assert.Equal(0, Cv2.CountNonZero(difference));
            }
        }
    }

    [Fact]
    public void MaskOfAnotherSize_IsAnError()
    {
        using Mat image = Gradient();
        using Mat mask = ScratchMask(new Size(80, 60));

        (Mat? result, NodeOutcome? outcome) = Run(image, PortType.GrayImage, mask, InpaintAlgorithm.Telea);
        Assert.Null(result);
        Assert.Equal(NodeStatus.Failed, outcome?.Status);
        Assert.Contains("same size", outcome?.Message);
    }
}
