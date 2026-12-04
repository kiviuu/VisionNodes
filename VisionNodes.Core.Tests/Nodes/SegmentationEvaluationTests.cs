using OpenCvSharp;
using VisionNodes.Core.Algorithms;
using VisionNodes.Core.Batch;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Export.Python;
using VisionNodes.Core.IO;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.Analysis;
using VisionNodes.Core.Nodes.Conversion;
using VisionNodes.Core.Nodes.IO;
using VisionNodes.Core.Nodes.Segmentation;
using VisionNodes.Core.Nodes.Thresholding;
using VisionNodes.Core.Registry;
using VisionNodes.Core.Tests.Export;

namespace VisionNodes.Core.Tests.Nodes;

/// <summary>Ground truth and Evaluate segmentation: the matching, the file lookup, the editor, a batch run, the export.</summary>
public sealed class SegmentationEvaluationTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "visionnodes-evaluation", Guid.NewGuid().ToString("N"));

    public SegmentationEvaluationTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
            // Temporary files: left for the system's cleanup.
        }
    }

    private static Mat Labels(params (int Label, Rect Box)[] objects)
    {
        var labels = new Mat(60, 100, MatType.CV_32SC1, Scalar.All(0));
        foreach ((int label, Rect box) in objects)
        {
            labels[box].SetTo(Scalar.All(label));
        }
        return labels;
    }

    // ---- the matching ----

    [Fact]
    public void IdenticalObjects_ArePerfect()
    {
        using Mat truth = Labels((1, new Rect(5, 5, 20, 20)), (2, new Rect(40, 5, 20, 20)));
        using Mat found = Labels((7, new Rect(5, 5, 20, 20)), (3, new Rect(40, 5, 20, 20))); // other numbers: no matter

        SegmentationScores scores = SegmentationEvaluation.Evaluate(found, truth, 0.5, out Mat comparison);
        comparison.Dispose();

        Assert.Equal((2, 0, 0), (scores.Correct, scores.Wrong, scores.Missed));
        Assert.Equal(1, scores.F1);
        Assert.Equal(1, scores.MeanIoU);
        Assert.Equal(1, scores.PixelIoU);
    }

    [Fact]
    public void CorrectWrongAndMissed_AreCountedByIoU()
    {
        // Truth: A, B, C. Found: A shifted a little (IoU 0.82), B only partly (IoU 0.3), D where nothing is.
        using Mat truth = Labels((1, new Rect(0, 0, 20, 20)), (2, new Rect(30, 0, 20, 20)), (3, new Rect(60, 0, 20, 20)));
        using Mat found = Labels((1, new Rect(2, 0, 20, 20)), (2, new Rect(30, 0, 6, 20)), (3, new Rect(30, 40, 20, 10)));

        SegmentationScores scores = SegmentationEvaluation.Evaluate(found, truth, 0.5, out Mat comparison);

        using (comparison)
        {
            Assert.Equal((1, 2, 2), (scores.Correct, scores.Wrong, scores.Missed));
            Assert.Equal(1.0 / 3, scores.Precision, 9);
            Assert.Equal(1.0 / 3, scores.Recall, 9);
            Assert.Equal(1.0 / 3, scores.F1, 9);
            Assert.Equal(360.0 / 440, scores.MeanIoU, 9);
            // The picture: correct green, wrong red, missed blue (only where nothing was found).
            Assert.Equal(new Vec3b(0, 200, 0), comparison.At<Vec3b>(10, 10));
            Assert.Equal(new Vec3b(0, 0, 230), comparison.At<Vec3b>(10, 35));
            Assert.Equal(new Vec3b(230, 120, 0), comparison.At<Vec3b>(10, 45));
            Assert.Equal(new Vec3b(230, 120, 0), comparison.At<Vec3b>(10, 70));
            Assert.Equal(new Vec3b(0, 0, 230), comparison.At<Vec3b>(45, 35));
        }

        // A lower threshold accepts the partial B too.
        SegmentationScores lenient = SegmentationEvaluation.Evaluate(found, truth, 0.25, out Mat other);
        other.Dispose();
        Assert.Equal((2, 1, 1), (lenient.Correct, lenient.Wrong, lenient.Missed));
    }

    [Fact]
    public void EmptyMaps_HaveDefinedScores()
    {
        using Mat empty = Labels();
        using Mat truth = Labels((1, new Rect(0, 0, 10, 10)));

        SegmentationScores nothing = SegmentationEvaluation.Evaluate(empty, empty, 0.5, out Mat a);
        SegmentationScores missedAll = SegmentationEvaluation.Evaluate(empty, truth, 0.5, out Mat b);
        a.Dispose();
        b.Dispose();

        Assert.Equal((1.0, 1.0, 1.0), (nothing.Precision, nothing.Recall, nothing.F1));
        Assert.Equal((0.0, 0.0, 0.0), (missedAll.Precision, missedAll.Recall, missedAll.F1));
    }

    [Fact]
    public void DifferentSizes_AreAnError()
    {
        using Mat small = new(10, 10, MatType.CV_32SC1, Scalar.All(0));
        using Mat truth = Labels();

        Assert.Throws<InvalidOperationException>(() => SegmentationEvaluation.Evaluate(small, truth, 0.5, out _));
    }

    // ---- reading ground truth files ----

    [Fact]
    public void Regions_SplitAValueIntoItsPieces_Values_DoNot()
    {
        // A colouring like BBBC039: value 1 twice (two separate nuclei), value 2 once - in the red channel of RGBA.
        using var image = new Mat(30, 60, MatType.CV_8UC4, Scalar.All(0));
        image[new Rect(0, 0, 10, 10)].SetTo(new Scalar(0, 0, 1, 255));
        image[new Rect(40, 0, 10, 10)].SetTo(new Scalar(0, 0, 1, 255));
        image[new Rect(10, 0, 10, 10)].SetTo(new Scalar(0, 0, 2, 255)); // touches the first one: another value

        using Mat regions = GroundTruthLabels.FromImage(image, GroundTruthObjects.Regions);
        using Mat values = GroundTruthLabels.FromImage(image, GroundTruthObjects.Values);

        Assert.Equal(3, LabelRegions.Find(regions).Count);
        Assert.Equal(2, LabelRegions.Find(values).Count);
    }

    [Fact]
    public void A16BitLabelMap_KeepsItsValues()
    {
        using var image = new Mat(20, 20, MatType.CV_16UC1, Scalar.All(0));
        image[new Rect(0, 0, 5, 5)].SetTo(Scalar.All(1000));
        image[new Rect(10, 10, 5, 5)].SetTo(Scalar.All(60000));

        using Mat labels = GroundTruthLabels.FromImage(image, GroundTruthObjects.Values);

        Assert.Equal(2, LabelRegions.Find(labels).Count);
        Assert.Equal(MatType.CV_32SC1, labels.Type());
    }

    // ---- in a graph: editor and batch ----

    /// <summary>Two images with squares, and per image a mask "{name}_mask.png" with exactly the squares Otsu finds.</summary>
    private (string Images, string Truth) WriteData(int[] squaresPerImage, int missingInTruth = 0)
    {
        string images = Directory.CreateDirectory(Path.Combine(_folder, "images")).FullName;
        string truth = Directory.CreateDirectory(Path.Combine(_folder, "truth")).FullName;
        for (int i = 0; i < squaresPerImage.Length; i++)
        {
            using var image = new Mat(40, 120, MatType.CV_8UC1, Scalar.All(20));
            using var mask = new Mat(40, 120, MatType.CV_8UC1, Scalar.All(0));
            for (int s = 0; s < squaresPerImage[i]; s++)
            {
                var box = new Rect(5 + s * 30, 10, 20, 20);
                image[box].SetTo(Scalar.All(220));
                if (s >= missingInTruth)
                {
                    mask[box].SetTo(Scalar.All(255));
                }
            }
            ImageFile.Save(image, Path.Combine(images, $"img{i}.png"));
            ImageFile.Save(mask, Path.Combine(truth, $"img{i}_mask.png"));
        }
        return (images, truth);
    }

    /// <summary>Image folder -> Grayscale -> Otsu -> Connected components -> Evaluate (found); Ground truth -> Evaluate (truth).</summary>
    private static Graph Pipeline(string images, string truth, string output, out EvaluateSegmentationNode evaluate,
        out GroundTruthNode groundTruth)
    {
        var graph = new Graph();
        var source = graph.AddNode(new ImageFolderNode { Folder = images, PreviewIndex = 2 });
        var gray = graph.AddNode(new GrayscaleNode());
        var otsu = graph.AddNode(new OtsuThresholdNode());
        var components = graph.AddNode(new ConnectedComponentsNode());
        groundTruth = graph.AddNode(new GroundTruthNode { Folder = truth, FileName = "{name}_mask.png" });
        evaluate = graph.AddNode(new EvaluateSegmentationNode());
        var out_ = graph.AddNode(new OutputNode { Folder = output });
        Assert.True(graph.Connect(source.Id, ImageFolderNode.OutputPort, gray.Id, GrayscaleNode.InputPort).IsSuccess);
        Assert.True(graph.Connect(gray.Id, GrayscaleNode.OutputPort, otsu.Id, ThresholdNodeBase.InputPort).IsSuccess);
        Assert.True(graph.Connect(otsu.Id, ThresholdNodeBase.MaskPort, components.Id, ConnectedComponentsNode.InputPort).IsSuccess);
        Assert.True(graph.Connect(components.Id, ConnectedComponentsNode.LabelsPort, evaluate.Id, EvaluateSegmentationNode.FoundPort).IsSuccess);
        Assert.True(graph.Connect(groundTruth.Id, GroundTruthNode.LabelsPort, evaluate.Id, EvaluateSegmentationNode.TruthPort).IsSuccess);
        Assert.True(graph.Connect(evaluate.Id, EvaluateSegmentationNode.ComparisonPort, out_.Id, OutputNode.InputPort).IsSuccess);
        return graph;
    }

    [Fact]
    public async Task Editor_ComparesThePreviewImage_WithItsOwnGroundTruth()
    {
        (string images, string truth) = WriteData([1, 3], missingInTruth: 1);
        Graph graph = Pipeline(images, truth, Path.Combine(_folder, "out"), out EvaluateSegmentationNode evaluate, out _);
        await using var session = new EvaluationSession();

        // Preview # 2 = img1: 3 squares found, the mask has only 2 of them.
        using EvaluationReport report = (await session.EvaluateAsync(graph))!;

        Assert.True(report.GetOutcome(evaluate.Id)!.Status == NodeStatus.Succeeded, report.GetOutcome(evaluate.Id)!.Message);
        Assert.Equal(2, report.GetNumber(evaluate.Id, EvaluateSegmentationNode.CorrectPort));
        Assert.Equal(1, report.GetNumber(evaluate.Id, EvaluateSegmentationNode.WrongPort));
        Assert.Equal(0.8, report.GetNumber(evaluate.Id, EvaluateSegmentationNode.F1Port)!.Value, 9);
    }

    [Fact]
    public async Task Batch_ComparesEveryImage_WithItsOwnGroundTruth()
    {
        (string images, string truth) = WriteData([1, 3, 2], missingInTruth: 1);
        string output = Path.Combine(_folder, "out");
        Graph graph = Pipeline(images, truth, output, out _, out _);

        BatchPlan plan = BatchPlan.TryCreate(graph.CreateSnapshot(), out string? error)!;
        Assert.Null(error);
        BatchSummary summary = await BatchRunner.RunAsync(plan, new BatchOptions { MaxParallelism = 3 });

        Assert.Equal(3, summary.Succeeded);
        string[] csv = File.ReadAllLines(Path.Combine(output, BatchPlan.CsvFileName));
        int wrong = Array.IndexOf(csv[0].Split(','), "Evaluate segmentation / Wrong");
        Assert.True(wrong > 0, csv[0]);
        // Every image has exactly one square that its mask leaves out: one "wrong" each - each image got ITS file.
        Assert.All(csv.Skip(1), row => Assert.Equal("1", row.Split(',')[wrong]));
    }

    [Fact]
    public async Task AMissingFile_OrNoSource_IsExplained()
    {
        (string images, string truth) = WriteData([1]);
        await using var session = new EvaluationSession();

        var graph = new Graph();
        var alone = graph.AddNode(new GroundTruthNode { Folder = truth });
        using (EvaluationReport report = (await session.EvaluateAsync(graph))!)
        {
            Assert.Contains("Which image?", report.GetOutcome(alone.Id)!.Message);
        }

        graph.AddNode(new ImageFolderNode { Folder = images });
        alone.FileName = "{name}_other.png";
        using (EvaluationReport report = (await session.EvaluateAsync(graph))!)
        {
            Assert.Contains("'img0_other.png' is not in", report.GetOutcome(alone.Id)!.Message);
        }
    }

    [PythonFact]
    public async Task ExportedScript_ScoresLikeTheApp()
    {
        (string images, string truth) = WriteData([1, 3, 2], missingInTruth: 1);
        string output = Path.Combine(_folder, "out");
        Graph graph = Pipeline(images, truth, output, out _, out _);
        await BatchRunner.RunAsync(BatchPlan.TryCreate(graph.CreateSnapshot(), out _)!);

        string script = Path.Combine(_folder, "pipeline.py");
        File.WriteAllText(script, PythonExporter.Export(graph, graph, [], NodeRegistry.CreateDefault()).Code);
        string results = Path.Combine(_folder, "python");
        (int exit, string printed) = PythonEnvironment.Run(PythonEnvironment.Executable!,
            [script, images, "--truth", truth, "-o", results], TimeSpan.FromMinutes(2));

        Assert.True(exit == 0, printed);
        string[] app = File.ReadAllLines(Path.Combine(output, BatchPlan.CsvFileName));
        string[] python = File.ReadAllLines(Path.Combine(results, "measurements.csv"));
        Assert.Equal(app.Length, python.Length);
        // The script has no status / error columns: compare every Evaluate segmentation value by its column name.
        string[] appHeader = app[0].Split(','), pythonHeader = python[0].Split(',');
        string f1 = pythonHeader.Single(h => h.Contains("f1", StringComparison.OrdinalIgnoreCase));
        int appF1 = Array.IndexOf(appHeader, "Evaluate segmentation / F1"), pythonF1 = Array.IndexOf(pythonHeader, f1);
        for (int row = 1; row < app.Length; row++)
        {
            Assert.Equal(double.Parse(app[row].Split(',')[appF1], System.Globalization.CultureInfo.InvariantCulture),
                double.Parse(python[row].Split(',')[pythonF1], System.Globalization.CultureInfo.InvariantCulture), 9);
        }
        Assert.True(File.Exists(Path.Combine(results, "img0.png")), printed);
    }
}
