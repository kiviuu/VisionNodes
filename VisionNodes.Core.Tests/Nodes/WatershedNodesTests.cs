using OpenCvSharp;
using VisionNodes.Core.Algorithms;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.Segmentation;
using static VisionNodes.Core.Tests.Nodes.NodeHarness;

namespace VisionNodes.Core.Tests.Nodes;

public class WatershedNodesTests
{
    // ---- distance transform ----

    [Theory]
    [InlineData(DistanceMetric.Euclidean, 14)]  // sqrt(10^2 + 10^2) = 14.14
    [InlineData(DistanceMetric.CityBlock, 20)]  // 10 + 10
    [InlineData(DistanceMetric.Chessboard, 10)] // max(10, 10)
    public void Distance_DependsOnTheMetric(DistanceMetric metric, byte expected)
    {
        // All foreground except ONE background pixel in the corner: the distance at (10, 10) is the
        // distance to (0, 0), which is 10 steps right and 10 steps down.
        using var mask = new Mat(21, 21, MatType.CV_8UC1, Scalar.All(255));
        mask.Set(0, 0, (byte)0);
        var node = new DistanceTransformNode { Metric = metric, Normalize = false, Scale = 1 };

        using EvaluationCache cache = Run(node, mask, PortType.BinaryMask);

        Assert.Equal(expected, cache.GetImage(node.Id, DistanceTransformNode.OutputPort)!.At<byte>(10, 10));
    }

    [Fact]
    public void Distance_Normalized_CentreIsWhite_AndMaxIsReported()
    {
        // An 11 x 11 square: its centre is 6 pixels away from the nearest background pixel.
        using var mask = new Mat(21, 21, MatType.CV_8UC1, Scalar.All(0));
        Cv2.Rectangle(mask, new Rect(5, 5, 11, 11), Scalar.All(255), thickness: -1);
        var node = new DistanceTransformNode();

        using EvaluationCache cache = Run(node, mask, PortType.BinaryMask);
        Mat distance = cache.GetImage(node.Id, DistanceTransformNode.OutputPort)!;

        Assert.Equal(255, distance.At<byte>(10, 10));
        Assert.Equal(0, distance.At<byte>(2, 2));
        Assert.Equal(6.0, cache.GetNumber(node.Id, DistanceTransformNode.MaxPort)!.Value, precision: 3);
    }

    // ---- watershed ----

    /// <summary>Two overlapping discs (one blob in the mask) and one seed in the centre of each.</summary>
    private static (Mat Mask, Mat Seeds) TouchingDiscs()
    {
        var mask = new Mat(30, 40, MatType.CV_8UC1, Scalar.All(0));
        Cv2.Circle(mask, new Point(12, 15), 9, Scalar.All(255), thickness: -1);
        Cv2.Circle(mask, new Point(28, 15), 9, Scalar.All(255), thickness: -1);

        var seeds = new Mat(30, 40, MatType.CV_32SC1, Scalar.All(0));
        Cv2.Circle(seeds, new Point(12, 15), 2, Scalar.All(1), thickness: -1);
        Cv2.Circle(seeds, new Point(28, 15), 2, Scalar.All(2), thickness: -1);
        return (mask, seeds);
    }

    [Fact]
    public void Watershed_SplitsTouchingObjects()
    {
        (Mat mask, Mat seeds) = TouchingDiscs();
        using (mask)
        using (seeds)
        {
            var node = new WatershedNode();
            using EvaluationCache cache = Run(node,
                (WatershedNode.ImagePort, mask, PortType.GrayImage), // the mask itself as the "terrain"
                (WatershedNode.SeedsPort, seeds, PortType.Labels),
                (WatershedNode.MaskPort, mask, PortType.BinaryMask));
            Mat labels = cache.GetImage(node.Id, WatershedNode.OutputPort)!;
            labels.GetArray(out int[] values);

            Assert.Equal(1, labels.At<int>(15, 6));   // left disc
            Assert.Equal(2, labels.At<int>(15, 34));  // right disc
            Assert.Equal(0, labels.At<int>(2, 20));   // background
            Assert.Equal(0, labels.At<int>(0, 0));    // the image frame is not a border line
            Assert.All(values, v => Assert.InRange(v, -1, 2));
            // Somewhere in the neck between the discs (columns 18..22) runs the border line.
            Assert.Contains(Enumerable.Range(18, 5), x => labels.At<int>(15, x) == -1);
        }
    }

    [Fact]
    public void Watershed_DifferentSizes_FailWithMessage()
    {
        (Mat mask, Mat seeds) = TouchingDiscs();
        using (mask)
        using (seeds)
        using (var small = new Mat(10, 10, MatType.CV_8UC1, Scalar.All(0)))
        {
            var node = new WatershedNode();
            using EvaluationCache cache = RunUnchecked(node,
                (WatershedNode.ImagePort, small, PortType.GrayImage),
                (WatershedNode.SeedsPort, seeds, PortType.Labels),
                (WatershedNode.MaskPort, mask, PortType.BinaryMask));

            Assert.Equal(NodeStatus.Failed, cache.GetOutcome(node.Id)?.Status);
            Assert.Contains("same size", cache.GetOutcome(node.Id)?.Message);
        }
    }

    // ---- label overlay ----

    private static EvaluationCache RunOverlay(LabelOverlayNode node, out Mat result)
    {
        using var image = new Mat(10, 10, MatType.CV_8UC1, Scalar.All(100));
        using var labels = new Mat(10, 10, MatType.CV_32SC1, Scalar.All(0));
        Cv2.Rectangle(labels, new Rect(3, 3, 4, 4), Scalar.All(1), thickness: -1); // rows / columns 3..6

        EvaluationCache cache = Run(node,
            (LabelOverlayNode.ImagePort, image, PortType.GrayImage), (LabelOverlayNode.LabelsPort, labels, PortType.Labels));
        result = cache.GetImage(node.Id, LabelOverlayNode.OutputPort)!;
        return cache;
    }

    private static readonly Vec3b Gray = new(100, 100, 100);

    [Fact]
    public void Overlay_FillOnly()
    {
        using EvaluationCache cache = RunOverlay(new LabelOverlayNode { Opacity = 1, Outline = 0 }, out Mat result);

        Assert.Equal(LabelColors.ColorOf(1), result.At<Vec3b>(5, 5)); // object: its label colour
        Assert.Equal(Gray, result.At<Vec3b>(0, 0));                   // background: the image
    }

    [Fact]
    public void Overlay_OutlineOnly()
    {
        using EvaluationCache cache = RunOverlay(new LabelOverlayNode { Opacity = 0, Outline = 1 }, out Mat result);

        Assert.Equal(LabelColors.ColorOf(1), result.At<Vec3b>(3, 3)); // edge of the object
        Assert.Equal(Gray, result.At<Vec3b>(5, 5));                   // inside: untouched
        Assert.Equal(Gray, result.At<Vec3b>(2, 3));                   // just outside: untouched
    }
}
