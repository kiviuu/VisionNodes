using OpenCvSharp;
using VisionNodes.Core.Algorithms;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.Analysis;
using VisionNodes.Core.Nodes.Segmentation;
using VisionNodes.Core.Nodes.Thresholding;
using static VisionNodes.Core.Tests.Nodes.NodeHarness;

namespace VisionNodes.Core.Tests.Nodes;

public class SegmentationTests
{
    /// <summary>Black image of the given type with rectangles filled with the given values.</summary>
    private static Mat Draw(MatType type, int size, params (Rect Rect, int Value)[] shapes)
    {
        var image = new Mat(size, size, type, Scalar.All(0));
        foreach ((Rect rect, int value) in shapes)
        {
            Cv2.Rectangle(image, rect, Scalar.All(value), thickness: -1);
        }
        return image;
    }

    private static Mat Mask(params Rect[] whiteRects) =>
        Draw(MatType.CV_8UC1, 20, whiteRects.Select(r => (r, 255)).ToArray());

    // ---- connected components ----

    [Fact]
    public void ConnectedComponents_CountsSeparateObjects()
    {
        using Mat mask = Mask(new Rect(1, 1, 3, 3), new Rect(10, 1, 2, 5), new Rect(5, 12, 6, 6));
        var node = new ConnectedComponentsNode();

        using EvaluationCache cache = Run(node, mask, PortType.BinaryMask);

        Assert.Equal(3, cache.GetNumber(node.Id, ConnectedComponentsNode.CountPort));
        Mat labels = cache.GetImage(node.Id, ConnectedComponentsNode.LabelsPort)!;
        Assert.Equal(MatType.CV_32SC1, labels.Type());
        Cv2.MinMaxLoc(labels, out double min, out double max);
        Assert.Equal((0.0, 3.0), (min, max)); // background 0, objects 1..3
    }

    [Theory]
    [InlineData(Connectivity.Four, 2)]  // corner contact does not connect
    [InlineData(Connectivity.Eight, 1)] // corner contact connects
    public void Connectivity_DecidesWhetherDiagonalPixelsTouch(Connectivity connectivity, int expectedObjects)
    {
        using Mat mask = Mask(new Rect(5, 5, 1, 1), new Rect(6, 6, 1, 1)); // touching only at a corner
        var node = new ConnectedComponentsNode { Connectivity = connectivity };

        using EvaluationCache cache = Run(node, mask, PortType.BinaryMask);

        Assert.Equal(expectedObjects, cache.GetNumber(node.Id, ConnectedComponentsNode.CountPort));
    }

    // ---- remove small objects ----

    [Fact]
    public void RemoveSmallObjects_KeepsOnlyObjectsAtLeastMinimumArea()
    {
        // Areas 1, 4 and 25.
        using Mat mask = Mask(new Rect(1, 1, 1, 1), new Rect(5, 1, 2, 2), new Rect(10, 10, 5, 5));
        var node = new RemoveSmallObjectsNode { MinimumArea = 5 };

        using EvaluationCache cache = Run(node, mask, PortType.BinaryMask);
        Mat result = cache.GetImage(node.Id, RemoveSmallObjectsNode.OutputPort)!;

        Assert.Equal(25, Cv2.CountNonZero(result));
        Assert.All(Pixels(result), v => Assert.True(v is 0 or 255));
    }

    // ---- measurements (algorithm) ----

    [Fact]
    public void Measure_AreaAndBoundaryPixels()
    {
        // Label 1: 3x3 square -> area 9, perimeter 8 (only the centre pixel is interior).
        // Label 2: single pixel -> area 1, perimeter 1.
        using Mat labels = Draw(MatType.CV_32SC1, 10, (new Rect(2, 2, 3, 3), 1), (new Rect(7, 7, 1, 1), 2));

        ObjectMeasurementResult result = ObjectMeasurements.Measure(labels);

        Assert.Equal(2, result.Count);
        Assert.Equal((9L, 8L), (result.Area[1], result.Perimeter[1]));
        Assert.Equal((1L, 1L), (result.Area[2], result.Perimeter[2]));
    }

    [Fact]
    public void Measure_ObjectTouchingImageBorder_CountsBorderPixelsAsPerimeter()
    {
        // The whole 4x4 image is one object: every pixel except the inner 2x2 is on the image border.
        using Mat labels = Draw(MatType.CV_32SC1, 4, (new Rect(0, 0, 4, 4), 1));

        ObjectMeasurementResult result = ObjectMeasurements.Measure(labels);

        Assert.Equal((16L, 12L), (result.Area[1], result.Perimeter[1]));
    }

    [Fact]
    public void Measure_IgnoresGapsInLabelNumbers()
    {
        using Mat labels = Draw(MatType.CV_32SC1, 10, (new Rect(0, 0, 2, 2), 1), (new Rect(5, 5, 2, 2), 4));

        ObjectMeasurementResult result = ObjectMeasurements.Measure(labels);

        Assert.Equal([1, 4], result.Labels);
    }

    // ---- measurements (node) ----

    [Fact]
    public void MeasureNode_NoObjects_ReportsZeroInsteadOfNaN()
    {
        using var empty = new Mat(10, 10, MatType.CV_32SC1, Scalar.All(0));
        var node = new MeasureObjectsNode();

        using EvaluationCache cache = Run(node, empty, PortType.Labels);

        Assert.Equal(0, cache.GetNumber(node.Id, MeasureObjectsNode.CountPort));
        Assert.Equal(0, cache.GetNumber(node.Id, MeasureObjectsNode.MeanAreaPort));
    }

    // ---- colours ----

    [Fact]
    public void LabelColors_BackgroundBlackBoundaryWhiteObjectsDistinct()
    {
        using Mat labels = Draw(MatType.CV_32SC1, 4, (new Rect(0, 0, 1, 1), 1), (new Rect(1, 0, 1, 1), 2),
            (new Rect(2, 0, 1, 1), -1));
        using var colored = new Mat();

        LabelColors.Colorize(labels, colored);

        Assert.Equal(MatType.CV_8UC3, colored.Type());
        Assert.Equal(new Vec3b(0, 0, 0), colored.At<Vec3b>(3, 3));        // background
        Assert.Equal(new Vec3b(255, 255, 255), colored.At<Vec3b>(0, 2));  // boundary (-1)
        Assert.Equal(LabelColors.ColorOf(1), colored.At<Vec3b>(0, 0));
        Assert.NotEqual(colored.At<Vec3b>(0, 0), colored.At<Vec3b>(0, 1)); // neighbours differ
    }

    // ---- whole chain ----

    [Fact]
    public void Pipeline_GrayToMeasurements_CountsBlobs()
    {
        // Three bright squares (areas 36, 64, 100) on a dark, slightly textured background.
        using Mat gray = Draw(MatType.CV_8UC1, 60,
            (new Rect(0, 0, 60, 60), 40), (new Rect(5, 5, 6, 6), 200), (new Rect(30, 5, 8, 8), 210),
            (new Rect(10, 35, 10, 10), 190));

        var graph = new Graph();
        var source = graph.AddNode(new MatSourceNode(PortType.GrayImage, gray));
        var otsu = graph.AddNode(new OtsuThresholdNode());
        var components = graph.AddNode(new ConnectedComponentsNode());
        var measure = graph.AddNode(new MeasureObjectsNode());
        graph.Connect(source.Id, "out", otsu.Id, ThresholdNodeBase.InputPort);
        graph.Connect(otsu.Id, ThresholdNodeBase.MaskPort, components.Id, ConnectedComponentsNode.InputPort);
        graph.Connect(components.Id, ConnectedComponentsNode.LabelsPort, measure.Id, MeasureObjectsNode.InputPort);

        using EvaluationCache cache = GraphEvaluator.Evaluate(graph);

        Assert.Equal(3, cache.GetNumber(measure.Id, MeasureObjectsNode.CountPort));
        Assert.Equal(200, cache.GetNumber(measure.Id, MeasureObjectsNode.TotalAreaPort));
        Assert.Equal(200.0 / 3, cache.GetNumber(measure.Id, MeasureObjectsNode.MeanAreaPort));
    }
}
