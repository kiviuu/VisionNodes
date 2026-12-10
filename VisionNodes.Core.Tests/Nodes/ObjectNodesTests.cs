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
    [InlineData(LabelSelection.Largest, 1, 1, new byte[] { 0, 0, 255, 0 })] // 1 pixel each: the lower label
    [InlineData(LabelSelection.NearestToCentre, 1, 1, new byte[] { 0, 0, 255, 0 })] // middle at x = 1.5: 3 is half a pixel away
    public void SelectLabels(LabelSelection selection, int from, int to, byte[] expected)
    {
        using var labels = new Mat(1, 4, MatType.CV_32SC1);
        labels.SetArray(new[] { 0, -1, 3, 7 });
        var node = new SelectLabelsNode { Selection = selection, From = from, To = to };

        using EvaluationCache cache = Run(node, labels, PortType.Labels);

        Assert.Equal(expected, Pixels(cache.GetImage(node.Id, SelectLabelsNode.OutputPort)!));
    }

    [Fact]
    public void SelectLabels_LargestAndNearestToCentre_PickDifferentObjects()
    {
        // A big stain in the corner (1) and a small thing in the middle (2): the lesion-at-the-edge case.
        using var labels = new Mat(100, 100, MatType.CV_32SC1, Scalar.All(0));
        Cv2.Rectangle(labels, new Rect(0, 0, 40, 40), Scalar.All(1), thickness: -1);
        Cv2.Circle(labels, new Point(50, 50), 5, Scalar.All(2), thickness: -1);

        Assert.Equal(1, LabelPicker.Pick(labels, nearestToCentre: false));
        Assert.Equal(2, LabelPicker.Pick(labels, nearestToCentre: true));

        var node = new SelectLabelsNode { Selection = LabelSelection.NearestToCentre };
        using EvaluationCache cache = Run(node, labels, PortType.Labels);
        Mat mask = cache.GetImage(node.Id, SelectLabelsNode.OutputPort)!;
        using Mat expected = new Mat();
        Cv2.Compare(labels, Scalar.All(2), expected, CmpTypes.EQ);
        Assert.Equal(0, Cv2.Norm(mask, expected, NormTypes.L1)); // exactly the disc, nothing of the stain
    }

    [Fact]
    public void NearestToCentre_MeasuresToTheClosestPixel_NotToTheCentroid()
    {
        // A long bar whose tip is 2 px from the middle (its centroid ~25 px away) and a small disc 15 px below
        // (its centroid 20 px away): the bar is nearer - an outline reaching to the middle counts.
        using var labels = new Mat(101, 101, MatType.CV_32SC1, Scalar.All(0));
        Cv2.Rectangle(labels, new Rect(52, 49, 48, 3), Scalar.All(8), thickness: -1);
        Cv2.Circle(labels, new Point(50, 70), 5, Scalar.All(9), thickness: -1);

        Assert.Equal(8, LabelPicker.Pick(labels, nearestToCentre: true));
    }

    [Fact]
    public void NearestToCentre_OnATie_TakesTheLargerObject()
    {
        // 101 x 101: the middle is pixel (50, 50). Both objects are 10 px from it, on the same rows.
        using var labels = new Mat(101, 101, MatType.CV_32SC1, Scalar.All(0));
        Cv2.Rectangle(labels, new Rect(60, 48, 5, 5), Scalar.All(1), thickness: -1);   // 25 pixels
        Cv2.Rectangle(labels, new Rect(36, 40, 5, 21), Scalar.All(2), thickness: -1);  // 105 pixels, ends at x = 40

        Assert.Equal(2, LabelPicker.Pick(labels, nearestToCentre: true));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LargestAndNearest_WithoutObjects_GiveAnEmptyMask(bool nearest)
    {
        using var labels = new Mat(20, 30, MatType.CV_32SC1, Scalar.All(0));
        Cv2.Line(labels, new Point(0, 10), new Point(29, 10), Scalar.All(-1)); // a watershed border is no object
        Assert.Equal(0, LabelPicker.Pick(labels, nearest));

        var node = new SelectLabelsNode { Selection = nearest ? LabelSelection.NearestToCentre : LabelSelection.Largest };
        using EvaluationCache cache = Run(node, labels, PortType.Labels);
        Mat mask = cache.GetImage(node.Id, SelectLabelsNode.OutputPort)!;
        Assert.Equal(new Size(30, 20), mask.Size());
        Assert.Equal(0, Cv2.CountNonZero(mask));
    }

    [Fact]
    public void LabelPicker_OnAView_MeasuresFromTheMiddleOfTheView()
    {
        // A non-continuous ROI must neither be read as nothing (AsSpan of a view is empty) nor use the big image's middle.
        using var big = new Mat(100, 200, MatType.CV_32SC1, Scalar.All(0));
        Cv2.Circle(big, new Point(100, 50), 4, Scalar.All(1), thickness: -1);  // middle of the big image
        Cv2.Circle(big, new Point(150, 50), 4, Scalar.All(2), thickness: -1);  // middle of the right half
        using var right = new Mat(big, new Rect(100, 0, 100, 100));

        Assert.Equal(2, LabelPicker.Pick(right, nearestToCentre: true));
    }

    [Theory]
    [InlineData(1, 37, 53)]
    [InlineData(2, 40, 40)]
    [InlineData(3, 1, 17)]
    [InlineData(4, 64, 31)]
    public void LabelPicker_MatchesAPixelByPixelSearch(int seed, int rows, int cols)
    {
        // The picker works on runs of equal labels; this checks it against the plain definition on noisy maps
        // (short runs, gaps, -1, odd and even sizes) - ties included, because labels repeat a lot.
        var random = new Random(seed);
        var values = new int[rows * cols];
        for (int i = 0; i < values.Length; i++)
        {
            int roll = random.Next(10);
            values[i] = roll < 3 ? 0 : roll == 3 ? -1 : 1 + (i / 7 + random.Next(2)) % 6; // runs of 1..7 pixels
        }
        using var labels = new Mat(rows, cols, MatType.CV_32SC1);
        labels.SetArray(values);

        var area = new Dictionary<int, long>();
        var distance = new Dictionary<int, long>();
        for (int y = 0; y < rows; y++)
        {
            for (int x = 0; x < cols; x++)
            {
                int label = values[y * cols + x];
                if (label <= 0)
                {
                    continue;
                }
                long dx = 2L * x - (cols - 1), dy = 2L * y - (rows - 1);
                area[label] = area.GetValueOrDefault(label) + 1;
                distance[label] = Math.Min(distance.GetValueOrDefault(label, long.MaxValue), dx * dx + dy * dy);
            }
        }
        int largest = area.Keys.OrderByDescending(l => area[l]).ThenBy(l => l).First();
        int nearest = area.Keys.OrderBy(l => distance[l]).ThenByDescending(l => area[l]).ThenBy(l => l).First();

        Assert.Equal(largest, LabelPicker.Pick(labels, nearestToCentre: false));
        Assert.Equal(nearest, LabelPicker.Pick(labels, nearestToCentre: true));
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
