using OpenCvSharp;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.Analysis;
using static VisionNodes.Core.Tests.Nodes.NodeHarness;

namespace VisionNodes.Core.Tests.Nodes;

public class ContoursNodeTests
{
    /// <summary>Runs the node on a black gray image of the mask's size and returns the drawing.</summary>
    private static EvaluationCache Draw(ContoursNode node, Mat mask, out Mat result)
    {
        using var black = new Mat(mask.Size(), MatType.CV_8UC1, Scalar.All(0));
        EvaluationCache cache = Run(node,
            (ContoursNode.ImagePort, black, PortType.GrayImage), (ContoursNode.MaskPort, mask, PortType.BinaryMask));
        result = cache.GetImage(node.Id, ContoursNode.OutputPort)!;
        return cache;
    }

    /// <summary>A 16 x 16 square (rows / columns 2..17) with an 8 x 8 hole (6..13).</summary>
    private static Mat Ring()
    {
        var mask = new Mat(20, 20, MatType.CV_8UC1, Scalar.All(0));
        Cv2.Rectangle(mask, new Rect(2, 2, 16, 16), Scalar.All(255), thickness: -1);
        Cv2.Rectangle(mask, new Rect(6, 6, 8, 8), Scalar.All(0), thickness: -1);
        return mask;
    }

    [Fact]
    public void BoundingBox_IsDrawnInTheChosenColour_OnAColourCopyOfAGrayImage()
    {
        using var mask = new Mat(20, 30, MatType.CV_8UC1, Scalar.All(0));
        Cv2.Circle(mask, new Point(15, 10), 5, Scalar.All(255), thickness: -1); // box: columns 10..20, rows 5..15
        var node = new ContoursNode { Shape = ContourShape.BoundingBox, Color = OverlayColor.Red, Thickness = 1 };

        using EvaluationCache cache = Draw(node, mask, out Mat result);

        Assert.Equal(3, result.Channels());
        Assert.Equal(new Vec3b(0, 0, 255), result.At<Vec3b>(5, 15)); // middle of the top side: pure red (BGR)
        Assert.Equal(new Vec3b(0, 0, 0), result.At<Vec3b>(10, 15));  // inside: untouched
    }

    [Theory]
    [InlineData(false, 0)]   // outer outline only: the hole's edge stays black
    [InlineData(true, 255)]  // with holes: the hole's edge is drawn too
    public void Holes_AreDrawnOnlyWhenAsked(bool holes, byte expected)
    {
        using Mat ring = Ring();
        var node = new ContoursNode { Color = OverlayColor.White, Thickness = 1, Holes = holes };

        using EvaluationCache cache = Draw(node, ring, out Mat result);

        // Row 5 = the last object row above the hole: the hole's outline runs through it.
        Assert.Equal(expected, result.At<Vec3b>(5, 10).Item0);
        Assert.Equal(255, result.At<Vec3b>(2, 10).Item0); // the outer outline is always there
    }

    [Theory]
    [InlineData(ContourShape.Contour)]
    [InlineData(ContourShape.ConvexHull)]
    [InlineData(ContourShape.Polygon)]
    [InlineData(ContourShape.BoundingBox)]
    [InlineData(ContourShape.RotatedBox)]
    [InlineData(ContourShape.EnclosingCircle)]
    [InlineData(ContourShape.Ellipse)]
    public void EveryShape_HandlesBigTinyAndThinObjects(ContourShape shape)
    {
        // A ring, a single pixel and a 1-pixel-wide line: degenerate cases for fitEllipse & co.
        using Mat mask = Ring();
        mask.Set(0, 0, (byte)255);
        Cv2.Line(mask, new Point(0, 19), new Point(10, 19), Scalar.All(255));
        var node = new ContoursNode { Shape = shape };

        using EvaluationCache cache = Draw(node, mask, out Mat result); // Run asserts success
        using Mat channels = result.Reshape(1); // CountNonZero needs a single-channel view

        Assert.True(Cv2.CountNonZero(channels) > 0);
    }
}
