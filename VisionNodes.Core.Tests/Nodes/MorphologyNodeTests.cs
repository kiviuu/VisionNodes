using OpenCvSharp;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.Morphology;
using static VisionNodes.Core.Tests.Nodes.NodeHarness;

namespace VisionNodes.Core.Tests.Nodes;

public class MorphologyNodeTests
{
    /// <summary>15 x 15 black mask with white rectangles drawn by the test.</summary>
    private static Mat Mask(params Rect[] whiteRects)
    {
        var mask = new Mat(15, 15, MatType.CV_8UC1, Scalar.All(0));
        foreach (Rect rect in whiteRects)
        {
            Cv2.Rectangle(mask, rect, Scalar.All(255), thickness: -1); // -1 = filled
        }
        return mask;
    }

    private static int WhitePixels(MorphologyNode node, Mat input)
    {
        using EvaluationCache cache = Run(node, input, PortType.BinaryMask);
        return Cv2.CountNonZero(cache.GetImage(node.Id, MorphologyNode.OutputPort)!);
    }

    [Fact]
    public void Dilate_SinglePixelWithSquareElement_Becomes3x3()
    {
        using Mat dot = Mask(new Rect(7, 7, 1, 1));
        var node = new MorphologyNode { Operation = MorphologyOperation.Dilate, Shape = StructuringElementShape.Rectangle, Radius = 1 };

        Assert.Equal(9, WhitePixels(node, dot));
    }

    [Fact]
    public void Erode_3x3SquareWithSquareElement_BecomesSinglePixel()
    {
        using Mat square = Mask(new Rect(6, 6, 3, 3));
        var node = new MorphologyNode { Operation = MorphologyOperation.Erode, Shape = StructuringElementShape.Rectangle, Radius = 1 };

        Assert.Equal(1, WhitePixels(node, square));
    }

    [Fact]
    public void Open_RemovesSpeckButKeepsLargeObject()
    {
        // A 5x5 square survives an opening with a 3x3 element; a lone pixel does not.
        using Mat image = Mask(new Rect(2, 2, 5, 5), new Rect(12, 12, 1, 1));
        var node = new MorphologyNode { Operation = MorphologyOperation.Open, Shape = StructuringElementShape.Rectangle, Radius = 1 };

        Assert.Equal(25, WhitePixels(node, image));
    }

    [Fact]
    public void Close_FillsSmallHole()
    {
        using Mat image = Mask(new Rect(2, 2, 7, 7));
        image.Set(5, 5, (byte)0); // one-pixel hole in the middle
        var node = new MorphologyNode { Operation = MorphologyOperation.Close, Shape = StructuringElementShape.Rectangle, Radius = 1 };

        Assert.Equal(49, WhitePixels(node, image));
    }

    [Fact]
    public void Gradient_IsTheOutline()
    {
        // 5x5 square: dilated 7x7 (49) minus eroded 3x3 (9) = a 40-pixel ring.
        using Mat square = Mask(new Rect(5, 5, 5, 5));
        var node = new MorphologyNode { Operation = MorphologyOperation.Gradient, Shape = StructuringElementShape.Rectangle, Radius = 1 };

        Assert.Equal(40, WhitePixels(node, square));
    }

    [Fact]
    public void Iterations_RepeatTheOperation()
    {
        // Dilating twice with a 3x3 element = once with a 5x5 element.
        using Mat dot = Mask(new Rect(7, 7, 1, 1));
        var node = new MorphologyNode { Operation = MorphologyOperation.Dilate, Shape = StructuringElementShape.Rectangle, Radius = 1, Iterations = 2 };

        Assert.Equal(25, WhitePixels(node, dot));
    }
}
