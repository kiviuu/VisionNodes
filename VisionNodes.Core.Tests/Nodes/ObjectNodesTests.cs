using OpenCvSharp;
using VisionNodes.Core.Algorithms;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.Analysis;
using VisionNodes.Core.Nodes.Segmentation;
using VisionNodes.Core.Registry;
using static VisionNodes.Core.Tests.Nodes.NodeHarness;

namespace VisionNodes.Core.Tests.Nodes;

public class ObjectNodesTests
{
    /// <summary>A label map with a disc (label 3) and a 60 x 20 rectangle (label 7): gaps in the numbering on purpose.</summary>
    private static Mat DiscAndBar()
    {
        var labels = new Mat(120, 200, MatType.CV_32SC1, Scalar.All(0));
        Cv2.Circle(labels, new Point(50, 60), 30, Scalar.All(3), thickness: -1);
        Cv2.Rectangle(labels, new Rect(110, 50, 60, 20), Scalar.All(7), thickness: -1);
        return labels;
    }

    private static MeasurementTable Measure(Mat labels, bool huMoments = false) =>
        ObjectFeatures.Measure(labels, huMoments);

    private static double Value(MeasurementTable table, int row, string column) => table.Rows[row][table.IndexOf(column)];

    // ---- features ----

    [Fact]
    public void Disc_IsRoundAndCircular()
    {
        using Mat labels = DiscAndBar();
        MeasurementTable table = Measure(labels);

        Assert.Equal(3, Value(table, 0, ObjectFeatures.Label));
        Assert.InRange(Value(table, 0, ObjectFeatures.Area), Math.PI * 900 * 0.97, Math.PI * 900 * 1.03);
        Assert.InRange(Value(table, 0, ObjectFeatures.Circularity), 0.85, 1.0);
        Assert.InRange(Value(table, 0, ObjectFeatures.Elongation), 0.98, 1.02);
        Assert.InRange(Value(table, 0, ObjectFeatures.CentroidX), 49.5, 50.5);
        Assert.InRange(Value(table, 0, ObjectFeatures.CentroidY), 59.5, 60.5);
        Assert.InRange(Value(table, 0, ObjectFeatures.Solidity), 0.97, 1.0);
    }

    [Fact]
    public void Bar_ElongationIsTheRatioOfItsSides_AndItIsHorizontal()
    {
        using Mat labels = DiscAndBar();
        MeasurementTable table = Measure(labels);

        // A uniform rectangle: mu20 / m00 = w^2 / 12, mu02 / m00 = h^2 / 12 -> axis ratio = w / h = 3.
        Assert.Equal(7, Value(table, 1, ObjectFeatures.Label));
        Assert.InRange(Value(table, 1, ObjectFeatures.Elongation), 2.95, 3.05);
        Assert.InRange(Value(table, 1, ObjectFeatures.Orientation), -0.5, 0.5);
        Assert.Equal((110.0, 50.0, 60.0, 20.0),
            (Value(table, 1, ObjectFeatures.BoxX), Value(table, 1, ObjectFeatures.BoxY),
             Value(table, 1, ObjectFeatures.BoxWidth), Value(table, 1, ObjectFeatures.BoxHeight)));
    }

    [Fact]
    public void Orientation_IsCounterClockwiseFromHorizontal()
    {
        // OpenCV draws ellipse angles clockwise on screen (y points down): -45 is "up to the right".
        using var labels = new Mat(120, 120, MatType.CV_32SC1, Scalar.All(0));
        Cv2.Ellipse(labels, new Point(60, 60), new Size(40, 10), -45, 0, 360, Scalar.All(1), thickness: -1);

        Assert.InRange(Value(Measure(labels), 0, ObjectFeatures.Orientation), 43, 47);
    }

    [Fact]
    public void NotchedShape_HasLowSolidity()
    {
        // An "L": the convex hull fills the corner between the two arms.
        using var labels = new Mat(60, 60, MatType.CV_32SC1, Scalar.All(0));
        Cv2.Rectangle(labels, new Rect(5, 5, 40, 10), Scalar.All(1), thickness: -1);
        Cv2.Rectangle(labels, new Rect(5, 5, 10, 40), Scalar.All(1), thickness: -1);

        Assert.InRange(Value(Measure(labels), 0, ObjectFeatures.Solidity), 0.4, 0.75);
    }

    [Fact]
    public void SinglePixel_HasNoCircularity()
    {
        using var labels = new Mat(10, 10, MatType.CV_32SC1, Scalar.All(0));
        labels.Set(5, 5, 1);
        MeasurementTable table = Measure(labels);

        Assert.Equal(1, Value(table, 0, ObjectFeatures.Area));
        Assert.True(double.IsNaN(Value(table, 0, ObjectFeatures.Circularity)));
    }

    [Fact]
    public void HuMoments_AddSevenColumns()
    {
        using Mat labels = DiscAndBar();
        MeasurementTable table = Measure(labels, huMoments: true);

        Assert.Equal(ObjectFeatures.Columns(false).Count + 7, table.Columns.Count);
        Assert.True(Value(table, 0, "Hu 1") > 0);
    }

    // ---- nodes ----

    [Fact]
    public void ObjectFeaturesNode_OutputsTableAndCount()
    {
        using Mat labels = DiscAndBar();
        var node = new ObjectFeaturesNode();

        using EvaluationCache cache = Run(node, labels, PortType.Labels);

        Assert.Equal(2, cache.GetNumber(node.Id, ObjectFeaturesNode.CountPort));
        Assert.Equal(node.GetTableColumns(ObjectFeaturesNode.TablePort), cache.GetTable(node.Id, ObjectFeaturesNode.TablePort)!.Columns);
    }

    [Fact]
    public void FilterObjects_KeepsOnlyTheRoundOne()
    {
        using Mat labels = DiscAndBar();
        var graph = new Graph();
        var source = graph.AddNode(new MatSourceNode(PortType.Labels, labels));
        var features = graph.AddNode(new ObjectFeaturesNode());
        var filter = graph.AddNode(new FilterObjectsNode { Feature = ObjectFeature.Circularity, Minimum = 0.8, Maximum = 1 });
        graph.Connect(source.Id, "out", features.Id, ObjectFeaturesNode.InputPort);
        graph.Connect(source.Id, "out", filter.Id, FilterObjectsNode.LabelsPort);
        graph.Connect(features.Id, ObjectFeaturesNode.TablePort, filter.Id, FilterObjectsNode.TablePort);

        using EvaluationCache cache = GraphEvaluator.Evaluate(graph);
        Mat kept = cache.GetImage(filter.Id, FilterObjectsNode.OutputPort)!;

        Assert.Equal(3, kept.At<int>(60, 50));  // the disc keeps its label
        Assert.Equal(0, kept.At<int>(60, 140)); // the bar (circularity ~0.6) is gone
        Assert.Equal(1, cache.GetNumber(filter.Id, FilterObjectsNode.CountPort));
    }

    [Theory]
    [InlineData(LabelSelection.All, 1, 1, new byte[] { 0, 0, 255, 255 })]   // -1 border stays background
    [InlineData(LabelSelection.Range, 7, 7, new byte[] { 0, 0, 0, 255 })]
    [InlineData(LabelSelection.Range, 9, 2, new byte[] { 0, 0, 255, 255 })] // From > To is a range too
    public void SelectLabels(LabelSelection selection, int from, int to, byte[] expected)
    {
        using var labels = new Mat(1, 4, MatType.CV_32SC1);
        labels.SetArray(new[] { 0, -1, 3, 7 });
        var node = new SelectLabelsNode { Selection = selection, From = from, To = to };

        using EvaluationCache cache = Run(node, labels, PortType.Labels);

        Assert.Equal(expected, Pixels(cache.GetImage(node.Id, SelectLabelsNode.OutputPort)!));
    }

    [Fact]
    public void LabelOverlay_Numbers_AreDrawnInTheMiddleOfTheObject()
    {
        using var image = new Mat(120, 200, MatType.CV_8UC1, Scalar.All(0));
        using Mat labels = DiscAndBar();
        var without = new LabelOverlayNode { Opacity = 0, Outline = 0 };
        var with = new LabelOverlayNode { Opacity = 0, Outline = 0, Numbers = true };

        using EvaluationCache plain = Run(without,
            (LabelOverlayNode.ImagePort, image, PortType.GrayImage), (LabelOverlayNode.LabelsPort, labels, PortType.Labels));
        using EvaluationCache numbered = Run(with,
            (LabelOverlayNode.ImagePort, image, PortType.GrayImage), (LabelOverlayNode.LabelsPort, labels, PortType.Labels));

        // Around the disc's centre the numbered version has text pixels; the plain one is black there.
        using Mat centre = new Mat(numbered.GetImage(with.Id, LabelOverlayNode.OutputPort)!, new Rect(40, 50, 20, 20));
        using Mat plainCentre = new Mat(plain.GetImage(without.Id, LabelOverlayNode.OutputPort)!, new Rect(40, 50, 20, 20));
        Assert.True(Cv2.Sum(centre).Val0 > 0);
        Assert.Equal(0, Cv2.Sum(plainCentre).Val0);
    }

    // ---- contract: tables can be planned before running ----

    [Fact]
    public void EveryNodeWithATableOutput_DeclaresItsColumns()
    {
        IEnumerable<string> missing = NodeRegistry.CreateDefault().Nodes
            .Where(d => d.Create().Outputs.Any(p => p.Type == PortType.Table))
            .Where(d => !typeof(ITableProducer).IsAssignableFrom(d.NodeType))
            .Select(d => d.TypeId);

        Assert.Empty(missing);
    }
}
