using OpenCvSharp;
using VisionNodes.Core.Algorithms;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.IO;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.Detection;
using VisionNodes.Core.Tests.Export;

namespace VisionNodes.Core.Tests.Nodes;

/// <summary>The YOLO detector: reading the model file, the letterbox, decoding, suppression, the node's outputs.</summary>
public sealed class YoloDetectorTests
{
    private static readonly Scalar Red = new(0, 0, 255), Green = new(0, 255, 0);

    /// <summary>A black picture with coloured rectangles.</summary>
    private static Mat Picture(int width, int height, params (Rect Box, Scalar Colour)[] squares)
    {
        var image = new Mat(height, width, MatType.CV_8UC3, Scalar.All(0));
        foreach ((Rect box, Scalar colour) in squares)
        {
            image[box].SetTo(colour);
        }
        return image;
    }

    private static IReadOnlyList<DetectedObject> Detect(string model, Mat image, double confidence = 0.25, double overlap = 0.45,
        IReadOnlySet<int>? keep = null)
    {
        using OnnxNetworks.Lease lease = OnnxNetworks.Rent(model);
        return YoloDetector.Detect(lease.Net, lease.Info, image, confidence, overlap, keep);
    }

    // ---- the model file ----

    [Fact]
    public void ModelInfo_ReadsInputSizeNamesAndTask()
    {
        OnnxModelInfo info = OnnxModelInfo.Read(TinyYoloModel.Create(classes: 3, size: 96, grid: 3));

        Assert.Equal((96, 96), (info.InputWidth, info.InputHeight));
        Assert.Equal(["red", "green", "blue"], info.ClassNames);
        Assert.Equal("detect", info.Task);
        Assert.Equal("class 7", info.ClassName(7));
    }

    [Fact]
    public void ModelInfo_FreeInputSize_TakesTheTrainedSize()
    {
        byte[] model = TinyYoloModel.Create(dynamicInput: true, metadata: new Dictionary<string, string> { ["imgsz"] = "[320, 480]" });

        OnnxModelInfo info = OnnxModelInfo.Read(model);

        Assert.Equal((480, 320), (info.InputWidth, info.InputHeight)); // imgsz is (height, width)
        Assert.Empty(info.ClassNames);
        Assert.Null(info.Task);
    }

    [Theory]
    [InlineData("{0: 'fire', 1: 'smoke'}", new[] { "fire", "smoke" })]
    [InlineData("{0: \"o'clock\", 2: 'a\\\\b'}", new[] { "o'clock", "class 1", "a\\b" })]
    [InlineData("{}", new string[0])]
    public void ClassNames_AreReadFromPythonsDictNotation(string text, string[] expected) =>
        Assert.Equal(expected, OnnxModelInfo.ParseNames(text));

    [Fact]
    public void HostileMetadata_IsIgnored_NotAnUnexpectedException()
    {
        // A model file from somebody else: an escape .NET does not know, a size beyond int, an absurd size. Callers
        // expect InvalidDataException for a bad file - anything else would escape them (e.g. the Python export).
        byte[] model = TinyYoloModel.Create(dynamicInput: true, metadata: new Dictionary<string, string>
        {
            ["names"] = @"{0: 'a\q', 1: 'b\x'}",
            ["imgsz"] = "[99999999999, 640]"
        });

        OnnxModelInfo info = OnnxModelInfo.Read(model);

        Assert.Equal([@"a\q", @"b\x"], info.ClassNames);
        Assert.Equal((0, 0), (info.InputWidth, info.InputHeight)); // not usable: not fixed

        byte[] huge = TinyYoloModel.Create(dynamicInput: true, metadata: new Dictionary<string, string> { ["imgsz"] = "1000000" });
        Assert.Equal((0, 0), (OnnxModelInfo.Read(huge).InputWidth, OnnxModelInfo.Read(huge).InputHeight));
    }

    [Fact]
    public void NotAModel_GivesAClearError()
    {
        var error = Assert.Throws<InvalidDataException>(() => OnnxModelInfo.Read("Hello, I am a text file."u8.ToArray()));
        Assert.Contains("not an ONNX model", error.Message);
    }

    // ---- detection ----

    [Fact]
    public void RedSquare_IsOneClass0Object_InItsCell()
    {
        using Mat image = Picture(64, 64, (new Rect(0, 0, 32, 32), Red));

        IReadOnlyList<DetectedObject> found = Detect(TinyYoloModel.File(), image);

        DetectedObject only = Assert.Single(found);
        Assert.Equal(0, only.Class);
        Assert.Equal(1f, only.Confidence);
        Assert.Equal(new Rect(0, 0, 32, 32), only.Box);
    }

    [Fact]
    public void Confidence_LeavesOutWeakerObjects()
    {
        // Half the cell red: the model is 50 % sure.
        using Mat image = Picture(64, 64, (new Rect(32, 32, 32, 16), Red));

        Assert.Single(Detect(TinyYoloModel.File(), image, confidence: 0.4));
        Assert.Empty(Detect(TinyYoloModel.File(), image, confidence: 0.6));
    }

    [Fact]
    public void OtherAspectRatio_IsLetterboxedAndMappedBack()
    {
        // 128 x 64 -> scaled by 0.5 to 64 x 32, grey bands of 16 px above and below. The left half of the picture is
        // red: cell 0 (input 0..32 x 0..32) = 16 rows of grey + 16 rows of red.
        using Mat image = Picture(128, 64, (new Rect(0, 0, 64, 64), Red));

        DetectedObject found = Assert.Single(Detect(TinyYoloModel.File(), image), d => d.Box.Y == 0);

        // Input box (0, 0)-(32, 32) -> picture: x / 0.5, (y - 16) / 0.5 clipped to the picture.
        Assert.Equal(new Rect(0, 0, 64, 32), found.Box);
        Assert.Equal(0.5 + 0.5 * 114 / 255.0, found.Confidence, 3);
    }

    [Fact]
    public void Letterbox_IsUltralytics()
    {
        var box = YoloDetector.Letterbox.For(1920, 1080, 640, 640);

        Assert.Equal(1 / 3.0, box.Scale, 10);
        Assert.Equal((640, 360), (box.Width, box.Height));
        Assert.Equal((0, 140, 0, 140), (box.Left, box.Top, box.Right, box.Bottom));
    }

    [Fact]
    public void OverlappingBoxesOfAClass_AreSuppressed_AboveTheOverlap()
    {
        // Boxes twice the cell size: the two upper cells' boxes overlap with IoU 0.5 (clipped to the picture).
        string model = TinyYoloModel.File(boxScale: 2);
        using Mat image = Picture(64, 64, (new Rect(0, 0, 32, 32), Red), (new Rect(32, 0, 32, 32), new Scalar(0, 0, 204)));

        DetectedObject kept = Assert.Single(Detect(model, image, overlap: 0.45));
        Assert.Equal(1f, kept.Confidence); // the more confident stays

        Assert.Equal(2, Detect(model, image, overlap: 0.6).Count);
    }

    [Fact]
    public void DifferentClasses_AreNotSuppressed_AndCanBeFiltered()
    {
        string model = TinyYoloModel.File(boxScale: 2);
        using Mat image = Picture(64, 64, (new Rect(0, 0, 32, 32), Red), (new Rect(32, 0, 32, 32), Green));

        Assert.Equal([0, 1], Detect(model, image).Select(d => d.Class).Order());
        Assert.Equal([1], Detect(model, image, keep: new HashSet<int> { 1 }).Select(d => d.Class));
    }

    [Fact]
    public void EndToEndOutput_IsReadAsCornersScoreClass()
    {
        // 3 x 3 cells of 20 px; the class of cell (gx, gy) is (gx + gy) % 2; the score = red.
        using Mat image = Picture(60, 60, (new Rect(20, 0, 20, 20), Red), (new Rect(40, 40, 20, 20), Red));

        IReadOnlyList<DetectedObject> found = Detect(TinyYoloModel.File(size: 60, grid: 3, endToEnd: true), image);

        Assert.Equal(2, found.Count);
        Assert.Contains(found, d => d.Box == new Rect(20, 0, 20, 20) && d.Class == 1);
        Assert.Contains(found, d => d.Box == new Rect(40, 40, 20, 20) && d.Class == 0);
    }

    [Fact]
    public void ParallelUse_GivesTheSameAnswers()
    {
        string model = TinyYoloModel.File(boxScale: 2);
        using Mat image = Picture(64, 64, (new Rect(0, 0, 32, 32), Red), (new Rect(32, 32, 32, 32), Green));
        IReadOnlyList<DetectedObject> expected = Detect(model, image);

        var results = new IReadOnlyList<DetectedObject>[16];
        Parallel.For(0, results.Length, new ParallelOptions { MaxDegreeOfParallelism = 8 }, i => results[i] = Detect(model, image));

        Assert.All(results, r => Assert.Equal(expected, r));
    }

    [Fact]
    public void ChangedModelFile_IsLoadedAgain()
    {
        string path = Path.Combine(Path.GetTempPath(), "visionnodes-tests", "onnx", $"changing-{Guid.NewGuid():N}.onnx");
        try
        {
            File.WriteAllBytes(path, TinyYoloModel.Create(classes: 1));
            using (OnnxNetworks.Lease first = OnnxNetworks.Rent(path))
            {
                Assert.Equal(["red"], first.Info.ClassNames);
            }
            File.WriteAllBytes(path, TinyYoloModel.Create(classes: 2));
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1)); // a new time even on coarse file systems

            using OnnxNetworks.Lease second = OnnxNetworks.Rent(path);
            Assert.Equal(["red", "green"], second.Info.ClassNames);
        }
        finally
        {
            File.Delete(path);
        }
    }

    // ---- the node ----

    private static (NodeOutcome Outcome, Mat? Objects, MeasurementTable? Table, double? Count, string? Note) Run(YoloDetectorNode node, Mat image)
    {
        var graph = new Graph();
        Node source = graph.AddNode(new ConstantNode(PortType.Image, image));
        graph.AddNode(node);
        Assert.True(graph.Connect(source.Id, "out", node.Id, YoloDetectorNode.ImagePort).IsSuccess);
        using EvaluationCache cache = GraphEvaluator.Evaluate(graph);
        return (cache.GetOutcome(node.Id)!, cache.GetImage(node.Id, YoloDetectorNode.ObjectsPort)?.Clone(),
            cache.GetTable(node.Id, YoloDetectorNode.TablePort), cache.GetNumber(node.Id, YoloDetectorNode.CountPort),
            cache.GetOutcome(node.Id)!.Message);
    }

    [Fact]
    public void Node_GivesObjectsAsLabels_TheTableAndTheCount()
    {
        using Mat image = Picture(64, 64, (new Rect(0, 0, 32, 32), Red), (new Rect(32, 32, 32, 32), new Scalar(0, 190, 0)));
        var node = new YoloDetectorNode { ModelPath = TinyYoloModel.File() };

        var (outcome, objects, table, count, note) = Run(node, image);
        using (objects)
        {
            Assert.Equal(NodeStatus.Succeeded, outcome.Status);
            Assert.Equal(2, count);
            // Label 1 = the most confident (the full red), label 2 = the green one.
            Assert.Equal(1, objects!.At<int>(10, 10));
            Assert.Equal(2, objects.At<int>(50, 50));
            Assert.Equal(0, objects.At<int>(10, 50));
            Assert.Equal(YoloDetectorNode.Columns, table!.Columns);
            Assert.Equal([0, 1, 0, 0, 32, 32], table.Rows[0]);
            Assert.Equal(1, table.Rows[1][0]);
            Assert.Equal("Classes: red, green", note);
        }
    }

    [Fact]
    public void Node_OnlyClasses_ByNameOrNumber()
    {
        using Mat image = Picture(64, 64, (new Rect(0, 0, 32, 32), Red), (new Rect(32, 32, 32, 32), Green));

        Assert.Equal(1, Run(new YoloDetectorNode { ModelPath = TinyYoloModel.File(), Classes = "Green" }, image).Count);
        Assert.Equal(2, Run(new YoloDetectorNode { ModelPath = TinyYoloModel.File(), Classes = "0, green" }, image).Count);

        NodeOutcome unknown = Run(new YoloDetectorNode { ModelPath = TinyYoloModel.File(), Classes = "smoke" }, image).Outcome;
        Assert.Equal(NodeStatus.Failed, unknown.Status);
        Assert.Contains("no class 'smoke'", unknown.Message);
        Assert.Contains("red, green", unknown.Message);
    }

    [Fact]
    public void Node_WithoutModel_OrMissingFile_SaysSo()
    {
        using Mat image = Picture(64, 64);

        Assert.Contains("No model selected", Run(new YoloDetectorNode(), image).Outcome.Message);
        Assert.Contains("not found", Run(new YoloDetectorNode { ModelPath = Path.Combine(Path.GetTempPath(), "missing.onnx") }, image).Outcome.Message);
    }

    [Fact]
    public void Node_RefusesOtherTasks()
    {
        string path = Path.Combine(Path.GetTempPath(), "visionnodes-tests", "onnx", "classify-task.onnx");
        File.WriteAllBytes(path, TinyYoloModel.Create(metadata: new Dictionary<string, string> { ["task"] = "classify" }));
        using Mat image = Picture(64, 64);

        Assert.Contains("'classify' model", Run(new YoloDetectorNode { ModelPath = path }, image).Outcome.Message);
    }

    /// <summary>
    /// The Python export's golden cases run the detector on the shared sample picture: they only prove something if
    /// it finds objects there - and if the overlap setting changes the answer.
    /// </summary>
    [Fact]
    public void GoldenSample_GivesObjects()
    {
        using Samples samples = Samples.Create();
        var image = (Mat)samples.For(new YoloDetectorNode().Inputs[0]);

        Assert.NotEmpty(Detect(TinyYoloModel.File(), image));
        int merged = Detect(TinyYoloModel.File(boxScale: 2), image, confidence: 0.1).Count;
        int apart = Detect(TinyYoloModel.File(boxScale: 2), image, confidence: 0.1, overlap: 0.9).Count;
        Assert.InRange(merged, 1, apart - 1);
        Assert.Equal(3, Detect(TinyYoloModel.File(classes: 3, size: 96, grid: 4, boxScale: 1.5), image, confidence: 0.05)
            .Select(d => d.Class).Distinct().Count());
        Assert.NotEmpty(Detect(TinyYoloModel.File(size: 60, grid: 3, endToEnd: true), image, confidence: 0.1));
    }

    [Fact]
    public void Percent_IsRoundedHalfUp()
    {
        Assert.Equal(13, YoloDetector.Percent(0.125f));
        Assert.Equal(87, YoloDetector.Percent(0.874f));
        Assert.Equal(100, YoloDetector.Percent(1f));
    }
}
