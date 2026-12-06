using OpenCvSharp;
using VisionNodes.Core.Algorithms;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.IO;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.Analysis;
using VisionNodes.Core.Nodes.Detection;
using VisionNodes.Core.Tests.Export;

namespace VisionNodes.Core.Tests.Nodes;

/// <summary>
/// YOLO classifier: the centre crop (Ultralytics' Resize + CenterCrop), the probabilities of the tiny model (class c =
/// mean of colour channel c, softmax) and the node's outputs.
/// </summary>
public sealed class YoloClassifierTests
{
    private static readonly Scalar Red = new(0, 0, 255);
    private static readonly Scalar Green = new(0, 255, 0);

    /// <summary>softmax([4, 0]): a picture all of one colour with two classes and sharpness 4.</summary>
    private static readonly double Sure = Math.Exp(4) / (Math.Exp(4) + 1);

    private static IReadOnlyList<ClassScore> Classify(string model, Mat image)
    {
        using OnnxNetworks.Lease lease = OnnxNetworks.Rent(model);
        return YoloClassifier.Classify(lease.Net, lease.Info, image);
    }

    private static (NodeOutcome Outcome, EvaluationCache Cache) Run(YoloClassifierNode node, Mat image)
    {
        var graph = new Graph();
        Node source = graph.AddNode(new ConstantNode(PortType.Image, image));
        graph.AddNode(node);
        Assert.True(graph.Connect(source.Id, "out", node.Id, YoloClassifierNode.ImagePort).IsSuccess);
        EvaluationCache cache = GraphEvaluator.Evaluate(graph);
        return (cache.GetOutcome(node.Id)!, cache);
    }

    [Fact]
    public void RedPicture_IsRed()
    {
        using var image = new Mat(40, 40, MatType.CV_8UC3, Red);

        IReadOnlyList<ClassScore> scores = Classify(TinyYoloModel.ClassifierFile(), image);

        Assert.Equal(2, scores.Count);
        Assert.Equal(0, scores[0].Class);
        Assert.Equal(Sure, scores[0].Probability, 4);
        Assert.Equal(1 - Sure, scores[1].Probability, 4);
    }

    [Fact]
    public void MostLikelyFirst()
    {
        using var image = new Mat(32, 32, MatType.CV_8UC3, Green);

        IReadOnlyList<ClassScore> scores = Classify(TinyYoloModel.ClassifierFile(classes: 3), image);

        Assert.Equal([1, 0, 2], scores.Select(s => s.Class)); // green; red and blue tie at 0 -> the lower number first
        Assert.Equal(1, scores.Sum(s => s.Probability), 4);
    }

    [Fact]
    public void OnlyTheMiddleCounts()
    {
        // 96 x 32 into a 32 x 32 input: no scaling, the middle third is cut out - red; the green sides are cut off.
        using var image = new Mat(32, 96, MatType.CV_8UC3, Green);
        image[new Rect(32, 0, 32, 32)].SetTo(Red);

        Assert.Equal(0, Classify(TinyYoloModel.ClassifierFile(), image)[0].Class);
    }

    [Theory]
    [InlineData(100, 50)] // wide: the height limits
    [InlineData(50, 100)] // tall: the width limits
    [InlineData(20, 20)]  // small: enlarged
    [InlineData(33, 32)]  // nearly the input: only cut
    public void CenterCrop_IsTheInputSize(int width, int height)
    {
        using var image = new Mat(height, width, MatType.CV_8UC3, Scalar.All(0));

        using Mat crop = YoloClassifier.CenterCrop(image, 32, 32);

        Assert.Equal(new Size(32, 32), crop.Size());
        Assert.Equal(MatType.CV_8UC3, crop.Type());
    }

    [Fact]
    public void CenterCrop_TakesTheMiddleOfTheScaledPicture()
    {
        // 100 x 50 -> 64 x 32 (the height reaches 32), then x 16..47: a red column at x 40..59 of the original lands at
        // 25.6..38.4 scaled -> 9.6..22.4 in the crop.
        using var image = new Mat(50, 100, MatType.CV_8UC3, Scalar.All(0));
        image[new Rect(40, 0, 20, 50)].SetTo(Red);

        using Mat crop = YoloClassifier.CenterCrop(image, 32, 32);

        Assert.Equal(0, crop.At<Vec3b>(16, 5).Item2);
        Assert.Equal(255, crop.At<Vec3b>(16, 16).Item2);
        Assert.Equal(0, crop.At<Vec3b>(16, 27).Item2);
    }

    [Fact]
    public void GrayPicture_Works()
    {
        using var image = new Mat(32, 32, MatType.CV_8UC1, Scalar.All(255));

        IReadOnlyList<ClassScore> scores = Classify(TinyYoloModel.ClassifierFile(), image);

        Assert.Equal(0.5, scores[0].Probability, 4); // white: every channel the same -> a tie
        Assert.Equal(0, scores[0].Class);
    }

    [Fact]
    public void Node_GivesClassConfidenceTableAndCaption()
    {
        using var image = new Mat(48, 64, MatType.CV_8UC3, Green);
        var node = new YoloClassifierNode { ModelPath = TinyYoloModel.ClassifierFile(classes: 7) };

        (NodeOutcome outcome, EvaluationCache cache) = Run(node, image);
        using (cache)
        {
            Assert.Equal(NodeStatus.Succeeded, outcome.Status);
            Assert.Equal(1, cache.GetNumber(node.Id, YoloClassifierNode.ClassPort));
            // Two green classes (1 and 4) tie: each e^4 / (2 e^4 + 5); the lower number wins.
            Assert.Equal(Math.Exp(4) / (2 * Math.Exp(4) + 5), cache.GetNumber(node.Id, YoloClassifierNode.ConfidencePort)!.Value, 4);
            MeasurementTable table = cache.GetTable(node.Id, YoloClassifierNode.TablePort)!;
            Assert.Equal(YoloClassifierNode.Columns, table.Columns);
            Assert.Equal(YoloClassifierNode.TopClasses, table.Rows.Count); // 7 classes: the top 5
            Assert.Equal(1, table.Rows[0][0]);
            Assert.Equal(4, table.Rows[1][0]); // "green4": the other green class
            Mat overlay = cache.GetImage(node.Id, YoloClassifierNode.OutputPort)!;
            Assert.Equal(image.Size(), overlay.Size());
            using Mat difference = new Mat();
            Cv2.Absdiff(overlay, image, difference);
            Assert.True(Cv2.CountNonZero(difference.Reshape(1)) > 0); // the caption
            Assert.Contains("green", outcome.Message);
        }
    }

    [Fact]
    public void Node_RefusesADetectionModel_AndTheDetectorAClassifier()
    {
        using var image = new Mat(64, 64, MatType.CV_8UC3, Red);

        (NodeOutcome outcome, EvaluationCache cache) = Run(new YoloClassifierNode { ModelPath = TinyYoloModel.File() }, image);
        cache.Dispose();
        Assert.Equal(NodeStatus.Failed, outcome.Status);
        Assert.Contains("Use the YOLO detector", outcome.Message);

        var graph = new Graph();
        Node source = graph.AddNode(new ConstantNode(PortType.Image, image));
        var detector = (YoloDetectorNode)graph.AddNode(new YoloDetectorNode { ModelPath = TinyYoloModel.ClassifierFile() });
        Assert.True(graph.Connect(source.Id, "out", detector.Id, YoloDetectorNode.ImagePort).IsSuccess);
        using EvaluationCache detected = GraphEvaluator.Evaluate(graph);
        Assert.Contains("Use the YOLO classifier", detected.GetOutcome(detector.Id)!.Message);
    }

    [Fact]
    public void Node_WithoutModel_Fails()
    {
        using var image = new Mat(32, 32, MatType.CV_8UC3, Red);

        (NodeOutcome outcome, EvaluationCache cache) = Run(new YoloClassifierNode(), image);
        cache.Dispose();

        Assert.Contains("No model selected", outcome.Message);
    }

    /// <summary>
    /// The golden cases (Python export) run on the shared sample. Its middle is nearly as red as green (0.368 against
    /// 0.374): a close call, which the script must decide the same way.
    /// </summary>
    [Fact]
    public void GoldenSample_IsACloseCall()
    {
        using Samples samples = Samples.Create();
        var image = (Mat)samples.For(new YoloClassifierNode().Inputs[0]);

        IReadOnlyList<ClassScore> scores = Classify(TinyYoloModel.ClassifierFile(classes: 3), image);

        Assert.Equal([1, 0, 2], scores.Select(s => s.Class));
        Assert.InRange(scores[0].Probability - scores[1].Probability, 0.001, 0.02);
        Assert.Equal(1, scores.Sum(s => s.Probability), 4);
    }
}
