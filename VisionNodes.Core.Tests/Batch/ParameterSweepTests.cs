using OpenCvSharp;
using VisionNodes.Core.Batch;
using VisionNodes.Core.IO;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.Analysis;
using VisionNodes.Core.Nodes.Conversion;
using VisionNodes.Core.Nodes.Filters;
using VisionNodes.Core.Nodes.IO;
using VisionNodes.Core.Nodes.Segmentation;
using VisionNodes.Core.Nodes.Thresholding;
using VisionNodes.Core.Registry;

namespace VisionNodes.Core.Tests.Batch;

public sealed class ParameterSweepTests : IDisposable
{
    private static readonly NodeRegistry Registry = NodeRegistry.CreateDefault();
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "visionnodes-sweep", Guid.NewGuid().ToString("N"));
    private readonly string _images;
    private readonly string _truth;

    public ParameterSweepTests()
    {
        // Three images, each with a bright (220) and a dim (120) square; the truth has only the bright one. So a
        // threshold under 120 finds a wrong object, one between 120 and 220 is perfect, one above 220 finds nothing.
        _images = Directory.CreateDirectory(Path.Combine(_folder, "images")).FullName;
        _truth = Directory.CreateDirectory(Path.Combine(_folder, "truth")).FullName;
        for (int i = 0; i < 3; i++)
        {
            using var image = new Mat(40, 100, MatType.CV_8UC1, Scalar.All(10));
            using var mask = new Mat(40, 100, MatType.CV_8UC1, Scalar.All(0));
            image[new Rect(5 + i, 10, 20, 20)].SetTo(Scalar.All(220));
            image[new Rect(60, 10, 20, 20)].SetTo(Scalar.All(120));
            mask[new Rect(5 + i, 10, 20, 20)].SetTo(Scalar.All(255));
            ImageFile.Save(image, Path.Combine(_images, $"a{i}.png"));
            ImageFile.Save(mask, Path.Combine(_truth, $"a{i}.png"));
        }
    }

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

    /// <summary>Image folder -> Grayscale -> Fixed threshold -> Connected components -> Evaluate; Ground truth -> Evaluate.</summary>
    private Graph Pipeline(out FixedThresholdNode threshold, out EvaluateSegmentationNode evaluate)
    {
        var graph = new Graph();
        var source = graph.AddNode(new ImageFolderNode { Folder = _images });
        var gray = graph.AddNode(new GrayscaleNode());
        threshold = graph.AddNode(new FixedThresholdNode { Threshold = 128 });
        var components = graph.AddNode(new ConnectedComponentsNode());
        var truth = graph.AddNode(new GroundTruthNode { Folder = _truth });
        evaluate = graph.AddNode(new EvaluateSegmentationNode());
        Assert.True(graph.Connect(source.Id, ImageFolderNode.OutputPort, gray.Id, GrayscaleNode.InputPort).IsSuccess);
        Assert.True(graph.Connect(gray.Id, GrayscaleNode.OutputPort, threshold.Id, ThresholdNodeBase.InputPort).IsSuccess);
        Assert.True(graph.Connect(threshold.Id, ThresholdNodeBase.MaskPort, components.Id, ConnectedComponentsNode.InputPort).IsSuccess);
        Assert.True(graph.Connect(components.Id, ConnectedComponentsNode.LabelsPort, evaluate.Id, EvaluateSegmentationNode.FoundPort).IsSuccess);
        Assert.True(graph.Connect(truth.Id, GroundTruthNode.LabelsPort, evaluate.Id, EvaluateSegmentationNode.TruthPort).IsSuccess);
        return graph;
    }

    private static SweepParameter Find(GraphSnapshot snapshot, Node node, string parameter) =>
        SweepPlan.Parameters(snapshot, Registry).Single(p => p.NodeId == node.Id && p.Parameter.Name == parameter);

    private static int Column(SweepPlan plan, string header) =>
        plan.Columns.Select((c, i) => (c, i)).Single(x => x.c.Header == header).i;

    [Fact]
    public async Task OneParameter_EverySettingOnEveryImage_TheNumbersAveraged()
    {
        Graph graph = Pipeline(out FixedThresholdNode threshold, out _);
        GraphSnapshot snapshot = graph.CreateSnapshot();
        var axis = new SweepAxis(Find(snapshot, threshold, nameof(FixedThresholdNode.Threshold)), [50, 150, 240]);

        SweepPlan plan = SweepPlan.TryCreate(snapshot, [axis], out string? error)!;
        Assert.Null(error);
        Assert.Equal(9, plan.Evaluations);
        SweepResult result = await SweepRunner.RunAsync(plan, maxParallelism: 4);

        Assert.False(result.Cancelled);
        int f1 = Column(plan, "Evaluate segmentation / F1");
        int wrong = Column(plan, "Evaluate segmentation / Wrong");
        Assert.Equal([50, 150, 240], result.Rows.Select(r => (int)r.Values[0]));
        Assert.Equal(2.0 / 3, result.Rows[0].Means[f1]!.Value, 9); // the dim square is a wrong object
        Assert.Equal(1, result.Rows[0].Means[wrong]);
        Assert.Equal(1, result.Rows[1].Means[f1]);                  // the right threshold
        Assert.Equal(0, result.Rows[2].Means[f1]);                  // nothing found
        Assert.All(result.Rows, r => Assert.Equal(0, r.Failed));
        // The sweep never changed the graph itself.
        Assert.Equal(128, threshold.Threshold);
    }

    [Fact]
    public async Task TwoParameters_EveryCombination_TheLastChangingFastest()
    {
        Graph graph = Pipeline(out FixedThresholdNode threshold, out EvaluateSegmentationNode evaluate);
        GraphSnapshot snapshot = graph.CreateSnapshot();
        SweepPlan plan = SweepPlan.TryCreate(snapshot,
        [
            new SweepAxis(Find(snapshot, threshold, nameof(FixedThresholdNode.Threshold)), [50, 150]),
            new SweepAxis(Find(snapshot, evaluate, nameof(EvaluateSegmentationNode.IoUThreshold)), [0.5, 0.9, 0.95])
        ], out string? error)!;
        Assert.Null(error);

        SweepResult result = await SweepRunner.RunAsync(plan, maxParallelism: 2);

        Assert.Equal(6, result.Rows.Count);
        Assert.Equal([(50, 0.5), (50, 0.9), (50, 0.95), (150, 0.5), (150, 0.9), (150, 0.95)],
            result.Rows.Select(r => ((int)r.Values[0], (double)r.Values[1])));
        int f1 = Column(plan, "Evaluate segmentation / F1");
        Assert.All(result.Rows.Where(r => (int)r.Values[0] == 150), r => Assert.Equal(1, r.Means[f1]));
    }

    [Fact]
    public async Task OneImage_StillUsesSeveralWorkers_AndGivesTheSameNumbers()
    {
        // One image: the settings are split between the workers - the result must not depend on that.
        foreach (string extra in Directory.GetFiles(_images).Skip(1))
        {
            File.Delete(extra);
        }
        Graph graph = Pipeline(out FixedThresholdNode threshold, out _);
        GraphSnapshot snapshot = graph.CreateSnapshot();
        var axis = new SweepAxis(Find(snapshot, threshold, nameof(FixedThresholdNode.Threshold)),
            Enumerable.Range(0, 26).Select(i => (object)(i * 10)).ToList());
        SweepPlan plan = SweepPlan.TryCreate(snapshot, [axis], out _)!;

        SweepResult parallel = await SweepRunner.RunAsync(plan, maxParallelism: 8);
        SweepResult serial = await SweepRunner.RunAsync(plan, maxParallelism: 1);

        Assert.Equal(serial.Rows.Select(r => r.Means), parallel.Rows.Select(r => r.Means));
    }

    [Fact]
    public void Plan_RefusesWhatCannotRun()
    {
        Graph graph = Pipeline(out FixedThresholdNode threshold, out _);
        GraphSnapshot snapshot = graph.CreateSnapshot();
        SweepParameter parameter = Find(snapshot, threshold, nameof(FixedThresholdNode.Threshold));

        Assert.Null(SweepPlan.TryCreate(snapshot, [], out string? none));
        Assert.Contains("Choose a parameter", none);
        Assert.Null(SweepPlan.TryCreate(snapshot, [new SweepAxis(parameter, [1]), new SweepAxis(parameter, [2])], out string? twice));
        Assert.Contains("twice", twice);
        var many = Enumerable.Range(0, 256).Select(i => (object)i).ToList();
        SweepParameter iou = SweepPlan.Parameters(snapshot, Registry).Single(p => p.Parameter.Name == nameof(EvaluateSegmentationNode.IoUThreshold));
        Assert.Null(SweepPlan.TryCreate(snapshot, [new SweepAxis(parameter, many), new SweepAxis(iou, Enumerable.Range(1, 18).Select(i => (object)(i * 0.05)).ToList())], out string? tooMany));
        Assert.Contains("combinations", tooMany);

        var noNumbers = new Graph();
        var source = noNumbers.AddNode(new ImageFolderNode { Folder = _images });
        var blur = noNumbers.AddNode(new GaussianBlurNode());
        Assert.True(noNumbers.Connect(source.Id, ImageFolderNode.OutputPort, blur.Id, GaussianBlurNode.InputPort).IsSuccess);
        GraphSnapshot plain = noNumbers.CreateSnapshot();
        SweepParameter sigma = SweepPlan.Parameters(plain, Registry).First(p => p.NodeId == blur.Id);
        Assert.Null(SweepPlan.TryCreate(plain, [new SweepAxis(sigma, [1.0])], out string? noColumns));
        Assert.Contains("no numbers", noColumns);
    }

    [Fact]
    public void Parameters_AreTheComputingNodesNumbersSwitchesAndChoices()
    {
        Graph graph = Pipeline(out _, out _);

        IReadOnlyList<SweepParameter> parameters = SweepPlan.Parameters(graph.CreateSnapshot(), Registry);

        Assert.Contains(parameters, p => p.Label == "Threshold / Threshold");
        Assert.Contains(parameters, p => p.Label == "Threshold / Invert");
        Assert.Contains(parameters, p => p.Label == "Evaluate segmentation / IoU threshold");
        Assert.DoesNotContain(parameters, p => p.Label.StartsWith("Image folder", StringComparison.Ordinal)
                                               || p.Label.StartsWith("Ground truth", StringComparison.Ordinal));
    }

    [Fact]
    public void Values_AreParsedForTheParameterType()
    {
        ParameterDescriptor threshold = Registry.GetDescriptorOf<FixedThresholdNode>().Parameters.Single(p => p.Name == "Threshold");
        ParameterDescriptor invert = Registry.GetDescriptorOf<FixedThresholdNode>().Parameters.Single(p => p.Name == "Invert");
        ParameterDescriptor method = Registry.GetDescriptorOf<AdaptiveThresholdNode>().Parameters.Single(p => p.Name == "Method");
        ParameterDescriptor c = Registry.GetDescriptorOf<AdaptiveThresholdNode>().Parameters.Single(p => p.Name == "C");

        Assert.Equal([10, 20, 30], SweepValues.TryParse(threshold, "10; 20,30 20", out _)!); // duplicates dropped
        Assert.Equal([-1.5, 2.0], SweepValues.TryParse(c, "-1.5 2", out _)!);
        Assert.Equal([false, true], SweepValues.TryParse(invert, "false; TRUE", out _)!);
        Assert.Equal(2, SweepValues.TryParse(method, string.Join("; ", Enum.GetNames(typeof(AdaptiveMethod))), out _)!.Count);

        Assert.Null(SweepValues.TryParse(threshold, "300", out string? outside));
        Assert.Contains("outside 0 .. 255", outside);
        Assert.Null(SweepValues.TryParse(threshold, "2.5", out string? notWhole));
        Assert.Contains("whole number", notWhole);
        Assert.Null(SweepValues.TryParse(method, "Mean; Nope", out string? notAChoice));
        Assert.Contains("'Nope' is not one of", notAChoice);
        Assert.Null(SweepValues.TryParse(threshold, " ", out _));

        Assert.Equal("64; 96; 128; 160; 192", SweepValues.Suggest(threshold, 128)); // 5 around the current one
        Assert.Equal("false; true", SweepValues.Suggest(invert, false));
    }

    [Fact]
    public async Task Csv_HasOneRowPerSetting()
    {
        Graph graph = Pipeline(out FixedThresholdNode threshold, out _);
        GraphSnapshot snapshot = graph.CreateSnapshot();
        SweepPlan plan = SweepPlan.TryCreate(snapshot,
            [new SweepAxis(Find(snapshot, threshold, nameof(FixedThresholdNode.Threshold)), [150, 240])], out _)!;
        SweepResult result = await SweepRunner.RunAsync(plan);

        string[] lines = SweepRunner.ToCsv(plan, result).TrimEnd().Split(Environment.NewLine);

        Assert.Equal(3, lines.Length);
        Assert.StartsWith("Threshold / Threshold,", lines[0]);
        Assert.Contains("mean Evaluate segmentation / F1", lines[0]);
        Assert.EndsWith("failed images", lines[0]);
        Assert.StartsWith("150,", lines[1]);
    }
}
