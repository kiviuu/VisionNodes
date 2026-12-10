using System.Collections.Concurrent;
using System.Reflection;
using OpenCvSharp;
using VisionNodes.Core.Algorithms;
using VisionNodes.Core.Batch;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.IO;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.Analysis;
using VisionNodes.Core.Nodes.Conversion;
using VisionNodes.Core.Nodes.Detection;
using VisionNodes.Core.Nodes.IO;
using VisionNodes.Core.Nodes.Segmentation;
using VisionNodes.Core.Nodes.Thresholding;
using VisionNodes.Core.Registry;
using static VisionNodes.Core.Tests.Nodes.NodeHarness;

namespace VisionNodes.Core.Tests.Batch;

public sealed class BatchTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "VisionNodes.Tests", "wsad " + Guid.NewGuid().ToString("N"));
    private readonly string _input;
    private readonly string _output;

    public BatchTests()
    {
        _input = Directory.CreateDirectory(Path.Combine(_root, "wejście")).FullName;
        _output = Path.Combine(_root, "wyniki"); // not created: the run must create it
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    /// <summary>A black image with <paramref name="squares"/> separate gray squares (= objects after Otsu).</summary>
    private void WriteImage(string name, int squares)
    {
        using var image = new Mat(40, 100, MatType.CV_8UC1, Scalar.All(0));
        for (int i = 0; i < squares; i++)
        {
            Cv2.Rectangle(image, new Rect(5 + i * 30, 10, 20, 20), Scalar.All(200), thickness: -1);
        }
        ImageFile.Save(image, Path.Combine(_input, name));
    }

    /// <summary>Image folder -> Grayscale -> Otsu -> Output, and Otsu -> Measure objects.</summary>
    private Graph Pipeline(out OutputNode output)
    {
        var graph = new Graph();
        var source = graph.AddNode(new ImageFolderNode { Folder = _input });
        var gray = graph.AddNode(new GrayscaleNode());
        var otsu = graph.AddNode(new OtsuThresholdNode());
        var measure = graph.AddNode(new MeasureObjectsNode());
        output = graph.AddNode(new OutputNode { Folder = _output });
        graph.Connect(source.Id, ImageFolderNode.OutputPort, gray.Id, GrayscaleNode.InputPort);
        graph.Connect(gray.Id, GrayscaleNode.OutputPort, otsu.Id, ThresholdNodeBase.InputPort);
        graph.Connect(otsu.Id, ThresholdNodeBase.MaskPort, measure.Id, MeasureObjectsNode.InputPort);
        graph.Connect(otsu.Id, ThresholdNodeBase.MaskPort, output.Id, OutputNode.InputPort);
        return graph;
    }

    private static BatchPlan Plan(Graph graph)
    {
        BatchPlan? plan = BatchPlan.TryCreate(graph.CreateSnapshot(), out string? error);
        Assert.True(plan is not null, error);
        return plan;
    }

    private static string PlanError(Graph graph)
    {
        Assert.Null(BatchPlan.TryCreate(graph.CreateSnapshot(), out string? error));
        return error!;
    }

    /// <summary>
    /// Calls back immediately, on the reporting thread. Progress&lt;T&gt; would post the callbacks to the
    /// thread pool, so they could still be running when the test checks them.
    /// </summary>
    private sealed class ImmediateProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    // ---- running ----

    [Fact]
    public async Task Run_SavesEveryResult_AndWritesTheCsvInFileOrder()
    {
        WriteImage("a.png", squares: 1);
        WriteImage("b.png", squares: 2);
        WriteImage("c.png", squares: 3);
        File.WriteAllText(Path.Combine(_input, "d_broken.png"), "not an image");
        BatchPlan plan = Plan(Pipeline(out _));
        var reports = new ConcurrentQueue<BatchProgress>();

        BatchSummary summary = await BatchRunner.RunAsync(plan, new BatchOptions { MaxParallelism = 3 },
            new ImmediateProgress<BatchProgress>(reports.Enqueue));

        // One broken file fails, the others go on.
        Assert.Equal((4, 4, 1, false), (summary.Total, summary.Completed, summary.Failed, summary.Cancelled));
        Assert.EndsWith("d_broken.png", summary.Failures.Single().SourcePath);
        Assert.Equal(4, reports.Count);

        // Results: the masks, under the source names.
        Assert.Equal(["a.png", "b.png", "c.png"], Directory.GetFiles(_output, "*.png").Select(Path.GetFileName).Order());
        using (Mat saved = ImageFile.Load(Path.Combine(_output, "b.png")))
        {
            Assert.All(Pixels(saved), p => Assert.True(p is 0 or 255));
        }

        // CSV: header + one row per image, in file order although 3 workers finished in any order.
        string[] lines = File.ReadAllLines(plan.CsvPath!);
        string[] header = lines[0].Split(',');
        int objects = Array.IndexOf(header, "Measure objects / Objects");
        Assert.Equal(["file", "status", "error"], header.Take(3));
        Assert.True(objects > 0, lines[0]);
        Assert.Equal(["a.png,ok", "b.png,ok", "c.png,ok", "d_broken.png,failed"],
            lines.Skip(1).Select(line => string.Join(',', line.Split(',').Take(2))));
        Assert.Equal(["1", "2", "3"], lines.Skip(1).Take(3).Select(line => line.Split(',')[objects]));
    }

    [Fact]
    public async Task Run_AFileNameLikeAFormula_StaysTextInTheCsv()
    {
        // A spreadsheet runs a cell starting with = + - @ as a formula: file names (and error messages) must not.
        WriteImage("=HYPERLINK(1).png", squares: 1);
        WriteImage("-2.png", squares: 1);
        BatchPlan plan = Plan(Pipeline(out _));

        await BatchRunner.RunAsync(plan);

        string[] lines = File.ReadAllLines(plan.CsvPath!);
        Assert.Equal(["'-2.png", "'=HYPERLINK(1).png"], lines.Skip(1).Select(line => line.Split(',')[0]).Order(StringComparer.Ordinal));
        int objects = Array.IndexOf(lines[0].Split(','), "Measure objects / Objects");
        Assert.All(lines.Skip(1), line => Assert.Equal("1", line.Split(',')[objects])); // numbers stay numbers
    }

    [Fact]
    public async Task Run_WithObjectFeatures_WritesOneRowPerObject_InFileOrder()
    {
        WriteImage("a.png", squares: 1);
        WriteImage("b.png", squares: 3);
        WriteImage("c.png", squares: 2);
        Graph graph = Pipeline(out _);
        Node otsu = graph.Nodes.OfType<OtsuThresholdNode>().Single();
        var components = graph.AddNode(new ConnectedComponentsNode());
        var features = graph.AddNode(new ObjectFeaturesNode());
        graph.Connect(otsu.Id, ThresholdNodeBase.MaskPort, components.Id, ConnectedComponentsNode.InputPort);
        graph.Connect(components.Id, ConnectedComponentsNode.LabelsPort, features.Id, ObjectFeaturesNode.InputPort);
        BatchPlan plan = Plan(graph);

        await BatchRunner.RunAsync(plan, new BatchOptions { MaxParallelism = 3 });

        TableExport export = Assert.Single(plan.Tables);
        Assert.Equal("objects.csv", Path.GetFileName(export.FilePath));
        string[] lines = File.ReadAllLines(export.FilePath);
        Assert.Equal(["file", .. ObjectFeatures.Columns(false)], lines[0].Split(','));
        // 1 + 3 + 2 objects, grouped by file in file order; the area of every square is 20 x 20.
        Assert.Equal(["a.png", "b.png", "b.png", "b.png", "c.png", "c.png"], lines.Skip(1).Select(l => l.Split(',')[0]));
        int area = Array.IndexOf(lines[0].Split(','), ObjectFeatures.Area);
        Assert.All(lines.Skip(1), l => Assert.Equal("400", l.Split(',')[area]));
    }

    [Fact]
    public async Task Run_Cancelled_IsAResultNotAnException()
    {
        WriteImage("a.png", squares: 1);
        BatchPlan plan = Plan(Pipeline(out _));
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        BatchSummary summary = await BatchRunner.RunAsync(plan, cancellationToken: cts.Token);

        Assert.True(summary.Cancelled);
        Assert.Equal(0, summary.Completed);
        Assert.Single(File.ReadAllLines(plan.CsvPath!)); // the header is there, no rows
    }

    // ---- planning: mistakes are found before anything runs ----

    /// <summary>
    /// A YOLO node without its model fails on every image - the run still goes (it may write a data set), but the
    /// window says it once, before the start.
    /// </summary>
    [Fact]
    public void Plan_WarnsOnce_AboutModelNodesWithoutTheirModel()
    {
        WriteImage("a.png", 1);
        Graph graph = Pipeline(out _);
        Assert.Empty(Plan(graph).Warnings);

        var none = graph.AddNode(new YoloDetectorNode());
        var gone = graph.AddNode(new YoloClassifierNode { ModelPath = Path.Combine(_root, "deleted", "best.onnx") });
        var ready = graph.AddNode(new YoloSegmentationNode { ModelPath = Nodes.TinyYoloModel.File() });

        IReadOnlyList<string> warnings = Plan(graph).Warnings;
        Assert.Equal(2, warnings.Count);
        Assert.StartsWith("YOLO detector has no model", warnings[0]);
        Assert.Contains("cannot find its model best.onnx", warnings[1]);
        Assert.DoesNotContain(warnings, w => w.Contains("segmentation", StringComparison.OrdinalIgnoreCase)); // its file is there

        // Bypassed nodes do not run: nothing to warn about.
        Assert.True(graph.TrySetBypassed(none.Id, true, out _));
        Assert.True(graph.TrySetBypassed(gone.Id, true, out _));
        Assert.Empty(Plan(graph).Warnings);
        _ = ready;
    }

    /// <summary>Every node with a model-file parameter can be checked before a run.</summary>
    [Fact]
    public void EveryNodeWithAModelFile_CanBeCheckedBeforeARun()
    {
        var withModel = NodeRegistry.CreateDefault().Nodes
            .Where(d => d.NodeType.GetProperties().Any(p =>
                p.GetCustomAttribute<ParamAttribute>() is { Files: FileKind.OnnxModel }))
            .ToList();

        Assert.Contains(withModel, d => d.NodeType == typeof(YoloDetectorNode)); // the search itself finds them
        Assert.Empty(withModel.Where(d => !typeof(IModelFileNode).IsAssignableFrom(d.NodeType)).Select(d => d.TypeId));
    }

    [Fact]
    public void Plan_WithoutImageFolder_Fails()
    {
        var graph = new Graph();
        graph.AddNode(new OutputNode { Folder = _output });

        Assert.Contains("Image folder", PlanError(graph));
    }

    [Fact]
    public void Plan_WithoutOutputFolder_Fails()
    {
        WriteImage("a.png", 1);
        Graph graph = Pipeline(out OutputNode output);
        output.Folder = null;

        Assert.Contains("Batch: folder", PlanError(graph));
    }

    [Fact]
    public void Plan_SameNameFromTwoFiles_Fails_UntilTheExtensionIsInTheName()
    {
        WriteImage("a.png", 1);
        WriteImage("a.jpg", 1);
        Graph graph = Pipeline(out OutputNode output);

        Assert.Contains("would both be saved as 'a.png'", PlanError(graph));

        output.FileName = "{name}_{ext}";
        Assert.Equal(["a_jpg.png", "a_png.png"], Plan(graph).Items.Select(i => Path.GetFileName(i.OutputPath)));
    }

    [Fact]
    public void Plan_ResultOverwritingItsSource_Fails()
    {
        WriteImage("a.png", 1);
        Graph graph = Pipeline(out OutputNode output);
        output.Folder = _input; // same folder, same name, same format

        Assert.Contains("overwrite a source image", PlanError(graph));
    }

    [Fact]
    public void Plan_IndexIsPaddedSoResultsSortCorrectly()
    {
        for (int i = 0; i < 10; i++)
        {
            WriteImage($"img{i}.png", 1);
        }
        Graph graph = Pipeline(out OutputNode output);
        output.FileName = "result_{index}";

        IReadOnlyList<BatchItem> items = Plan(graph).Items;

        Assert.Equal("result_01.png", Path.GetFileName(items[0].OutputPath));
        Assert.Equal("result_10.png", Path.GetFileName(items[9].OutputPath));
    }

    [Fact]
    public void Plan_ColumnsOfRepeatedNodesAreNumbered()
    {
        WriteImage("a.png", 1);
        Graph graph = Pipeline(out _);
        graph.AddNode(new OtsuThresholdNode()); // a second Otsu: also a "Threshold" number

        IEnumerable<string> headers = Plan(graph).Columns.Select(c => c.Header);

        Assert.Contains("Otsu threshold #1 / Threshold", headers);
        Assert.Contains("Otsu threshold #2 / Threshold", headers);
    }
}
