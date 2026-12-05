using OpenCvSharp;
using VisionNodes.Core.Algorithms;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.IO;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.Detection;
using VisionNodes.Core.Nodes.Segmentation;
using VisionNodes.Core.Tests.Export;

namespace VisionNodes.Core.Tests.Nodes;

/// <summary>
/// YOLO segmentation: the masks from the prototypes, mapped back through the letterbox, and the node's outputs. The
/// tiny model's mask = the red pixels inside a box. Red squares on the 4-pixel grid of its prototypes give exact
/// edges; only the corners are rounded: the prototypes are scaled up bilinearly, and in a corner pixel only one of the
/// four blocks around it is red (1 pixel per corner at full scale, 6 when the picture is halved by the letterbox).
/// </summary>
public sealed class YoloSegmentationTests
{
    private static readonly Scalar Red = new(0, 0, 255);

    private static Mat Picture(int width, int height, params Rect[] redSquares)
    {
        var image = new Mat(height, width, MatType.CV_8UC3, Scalar.All(0));
        foreach (Rect box in redSquares)
        {
            image[box].SetTo(Red);
        }
        return image;
    }

    private static YoloResult Segment(string model, Mat image, double confidence = 0.25)
    {
        using OnnxNetworks.Lease lease = OnnxNetworks.Rent(model);
        return YoloDetector.Segment(lease.Net, lease.Info, image, confidence, 0.45, keep: null);
    }

    /// <summary>No mask pixel outside the red squares: the masks are the squares minus some corner pixels.</summary>
    private static void AssertInsideRed(Mat image, Mat union)
    {
        using Mat red = new Mat();
        Cv2.InRange(image, Red, Red, red);
        using Mat outside = new Mat();
        Cv2.Subtract(union, red, outside);
        Assert.Equal(0, Cv2.CountNonZero(outside));
    }

    /// <summary>The objects' masks painted into one picture (255 = some object's pixel).</summary>
    private static Mat Union(Size size, IReadOnlyList<DetectedObject> objects)
    {
        var union = new Mat(size, MatType.CV_8UC1, Scalar.All(0));
        foreach (DetectedObject o in objects)
        {
            using Mat part = new Mat(union, o.Box);
            part.SetTo(Scalar.All(255), o.Mask);
        }
        return union;
    }

    [Fact]
    public void Mask_IsTheObjectsPixels_InsideItsBox()
    {
        using Mat image = Picture(64, 64, new Rect(4, 4, 24, 24));

        using YoloResult result = Segment(TinyYoloModel.File(masks: 1), image);

        DetectedObject found = Assert.Single(result.Objects);
        Assert.Equal(new Rect(0, 0, 32, 32), found.Box);
        Assert.Equal(found.Box.Size, found.Mask!.Size());
        Assert.Equal(24 * 24 - 4, found.Area); // the square without its 4 corner pixels
        using Mat union = Union(image.Size(), result.Objects);
        AssertInsideRed(image, union);
    }

    [Fact]
    public void Masks_AreMappedBackThroughTheLetterbox()
    {
        // 128 x 64 -> half size with grey bands of 16 px: the square (8, 8, 48, 48) lands on (4, 20, 24, 24) in the
        // input, on the prototypes' grid. It touches two cells: two objects, each with its part of the square.
        using Mat image = Picture(128, 64, new Rect(8, 8, 48, 48));

        using YoloResult result = Segment(TinyYoloModel.File(masks: 1), image);

        Assert.Equal(2, result.Objects.Count);
        using Mat union = Union(image.Size(), result.Objects);
        AssertInsideRed(image, union);
        Assert.Equal(48 * 48 - 4 * 6, result.Objects.Sum(o => o.Area)); // 6 pixels per corner at half scale
        // Where the two boxes meet (y = 32) the mask goes on without a seam.
        Assert.Equal(255, union.At<byte>(31, 30));
        Assert.Equal(255, union.At<byte>(32, 30));
    }

    [Fact]
    public void EndToEndSegmentation_HasMasksToo()
    {
        // 3 x 3 cells of 20 px, prototypes of 15 x 15: a square of the cell (1, 0) on their grid.
        using Mat image = Picture(60, 60, new Rect(24, 4, 12, 12));

        using YoloResult result = Segment(TinyYoloModel.File(size: 60, grid: 3, endToEnd: true, masks: 1), image);

        DetectedObject found = Assert.Single(result.Objects);
        Assert.Equal(new Rect(20, 0, 20, 20), found.Box);
        Assert.Equal(1, found.Class);
        Assert.Equal(144 - 4, found.Area);
    }

    [Fact]
    public void Detector_TakesASegmentationModel_ForItsBoxes()
    {
        using Mat image = Picture(64, 64, new Rect(4, 4, 24, 24));
        using OnnxNetworks.Lease lease = OnnxNetworks.Rent(TinyYoloModel.File(masks: 2));

        DetectedObject found = Assert.Single(YoloDetector.Detect(lease.Net, lease.Info, image, 0.25, 0.45, null));

        Assert.Null(found.Mask);
        Assert.Equal(new Rect(0, 0, 32, 32), found.Box);
    }

    private static (NodeOutcome Outcome, EvaluationCache Cache) Run(Node node, Mat image)
    {
        var graph = new Graph();
        Node source = graph.AddNode(new ConstantNode(PortType.Image, image));
        graph.AddNode(node);
        Assert.True(graph.Connect(source.Id, "out", node.Id, "image").IsSuccess);
        EvaluationCache cache = GraphEvaluator.Evaluate(graph);
        return (cache.GetOutcome(node.Id)!, cache);
    }

    [Fact]
    public void Node_GivesLabelsMaskTableWithArea()
    {
        using Mat image = Picture(64, 64, new Rect(4, 4, 24, 24), new Rect(36, 36, 24, 24));
        var node = new YoloSegmentationNode { ModelPath = TinyYoloModel.File(masks: 1) };

        (NodeOutcome outcome, EvaluationCache cache) = Run(node, image);
        using (cache)
        {
            Assert.Equal(NodeStatus.Succeeded, outcome.Status);
            Assert.Equal(2, cache.GetNumber(node.Id, YoloSegmentationNode.CountPort));
            Mat labels = cache.GetImage(node.Id, YoloSegmentationNode.ObjectsPort)!;
            Assert.Equal(0, labels.At<int>(2, 2)); // inside the first box, outside the square
            Assert.NotEqual(0, labels.At<int>(10, 10));
            Assert.NotEqual(labels.At<int>(10, 10), labels.At<int>(50, 50));
            Assert.Equal(2 * (24 * 24 - 4), Cv2.CountNonZero(cache.GetImage(node.Id, YoloSegmentationNode.MaskPort)!));
            MeasurementTable table = cache.GetTable(node.Id, YoloSegmentationNode.TablePort)!;
            Assert.Equal("Area", table.Columns[^1]);
            Assert.All(table.Rows, row => Assert.Equal(24 * 24 - 4, row[^1]));
        }
    }

    [Fact]
    public void Node_RefusesADetectionModel()
    {
        using Mat image = Picture(64, 64);

        (NodeOutcome outcome, EvaluationCache cache) = Run(new YoloSegmentationNode { ModelPath = TinyYoloModel.File() }, image);
        cache.Dispose();

        Assert.Equal(NodeStatus.Failed, outcome.Status);
        Assert.Contains("Use the YOLO detector", outcome.Message);
    }

    [Fact]
    public void ModelWithoutTask_ButWithoutMasks_SaysItIsADetectionModel()
    {
        string path = Path.Combine(Path.GetTempPath(), "visionnodes-tests", "onnx", "no-task-detect.onnx");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, TinyYoloModel.Create(metadata: new Dictionary<string, string>()));
        using Mat image = Picture(64, 64);

        (NodeOutcome outcome, EvaluationCache cache) = Run(new YoloSegmentationNode { ModelPath = path }, image);
        cache.Dispose();

        Assert.Contains("gives no masks", outcome.Message);
    }

    /// <summary>The golden cases (Python export) run on the shared sample: they must find objects with masks there.</summary>
    [Fact]
    public void GoldenSample_GivesMasks()
    {
        using Samples samples = Samples.Create();
        var image = (Mat)samples.For(new YoloSegmentationNode().Inputs[0]);

        using YoloResult result = Segment(TinyYoloModel.File(boxScale: 2, masks: 2), image, confidence: 0.1);

        Assert.NotEmpty(result.Objects);
        Assert.Contains(result.Objects, o => o.Area > 0 && o.Area < o.Box.Width * o.Box.Height);
    }
}
