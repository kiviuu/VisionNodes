using OpenCvSharp;
using VisionNodes.Core.Batch;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Export.Python;
using VisionNodes.Core.IO;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.Conversion;
using VisionNodes.Core.Nodes.IO;
using VisionNodes.Core.Nodes.Thresholding;
using VisionNodes.Core.Registry;
using VisionNodes.Core.Tests.Export;

namespace VisionNodes.Core.Tests.Nodes;

/// <summary>The Video node, a batch run over a video, and the exported script on the same video.</summary>
public sealed class VideoNodeTests : IDisposable
{
    private const int FrameCount = 30;
    private const double Fps = 10;
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "visionnodes-video", Guid.NewGuid().ToString("N"));
    private readonly string _video;

    public VideoNodeTests()
    {
        Directory.CreateDirectory(_folder);
        _video = Path.Combine(_folder, "clip.avi");
        // MJPEG in AVI: OpenCV writes it without any codec installed. A bright square moves right, frame by frame.
        using var writer = new VideoWriter(_video, FourCC.MJPG, Fps, new Size(64, 48));
        Assert.True(writer.IsOpened());
        for (int i = 0; i < FrameCount; i++)
        {
            using var frame = new Mat(48, 64, MatType.CV_8UC3, new Scalar(30, 40, 50));
            Cv2.Rectangle(frame, new Rect(i, 14, 20, 20), new Scalar(230, 220, 210), -1);
            writer.Write(frame);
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

    private static (Mat Image, double Frame, double Time) Evaluate(VideoNode node)
    {
        var graph = new Graph();
        graph.AddNode(node);
        using EvaluationCache cache = GraphEvaluator.Evaluate(graph);
        NodeOutcome outcome = cache.GetOutcome(node.Id)!;
        Assert.True(outcome.Status == NodeStatus.Succeeded, outcome.Message);
        return (cache.GetImage(node.Id, VideoNode.OutputPort)!.Clone(),
            cache.GetNumber(node.Id, VideoNode.FramePort)!.Value, cache.GetNumber(node.Id, VideoNode.TimePort)!.Value);
    }

    [Fact]
    public void Preview_ShowsTheChosenFrame_WithItsNumberAndTime()
    {
        (Mat image, double frame, double time) = Evaluate(new VideoNode { FilePath = _video, PreviewFrame = 12 });
        using (image)
        {
            Assert.Equal(new Size(64, 48), image.Size());
            Assert.Equal(12, frame);
            Assert.Equal(1.2, time, 6);
            Assert.True(image.At<Vec3b>(24, 22).Item0 > 150); // the square, moved 12 px right
            Assert.True(image.At<Vec3b>(24, 5).Item0 < 100);
        }
    }

    [Fact]
    public void PreviewFrame_PastTheEnd_IsAnError()
    {
        var graph = new Graph();
        var node = graph.AddNode(new VideoNode { FilePath = _video, PreviewFrame = 500 });
        using EvaluationCache cache = GraphEvaluator.Evaluate(graph);

        Assert.Equal(NodeStatus.Failed, cache.GetOutcome(node.Id)!.Status);
        Assert.Contains("past the end", cache.GetOutcome(node.Id)!.Message);
    }

    [Fact]
    public void Plan_EveryNthFrame_BetweenFirstAndLast()
    {
        Assert.Equal([2, 9, 16, 23], new VideoNode { FilePath = _video, Step = 7, First = 2 }.PlanFrames());
        Assert.Equal([0, 5, 10], new VideoNode { FilePath = _video, Step = 5, Last = 12 }.PlanFrames());
        Assert.Throws<InvalidOperationException>(() => VideoFile.PlanFrames(30, 40, 0, 1));
    }

    private Graph Pipeline(out VideoNode video, out OutputNode output, out OtsuThresholdNode otsu)
    {
        var graph = new Graph();
        video = graph.AddNode(new VideoNode { FilePath = _video, Step = 4, First = 1 });
        var gray = graph.AddNode(new GrayscaleNode());
        otsu = graph.AddNode(new OtsuThresholdNode());
        output = graph.AddNode(new OutputNode { Folder = Path.Combine(_folder, "out"), FileName = "{name}" });
        Assert.True(graph.Connect(video.Id, VideoNode.OutputPort, gray.Id, GrayscaleNode.InputPort).IsSuccess);
        Assert.True(graph.Connect(gray.Id, GrayscaleNode.OutputPort, otsu.Id, ThresholdNodeBase.InputPort).IsSuccess);
        Assert.True(graph.Connect(otsu.Id, ThresholdNodeBase.MaskPort, output.Id, OutputNode.InputPort).IsSuccess);
        return graph;
    }

    [Fact]
    public async Task Batch_ProcessesTheFrames_InOrder_LikeThePreviewDoes()
    {
        Graph graph = Pipeline(out VideoNode video, out OutputNode output, out OtsuThresholdNode otsu);

        BatchPlan plan = BatchPlan.TryCreate(graph.CreateSnapshot(), out string? error)!;
        Assert.Null(error);
        Assert.True(plan.IsVideo);
        Assert.Equal([1, 5, 9, 13, 17, 21, 25, 29], plan.Items.Select(i => i.Frame!.Value));
        Assert.Equal("clip_05.png", Path.GetFileName(plan.Items[1].OutputPath)); // {name} = the video's name + the frame

        BatchSummary summary = await BatchRunner.RunAsync(plan, new BatchOptions { MaxParallelism = 3 });

        Assert.Equal(8, summary.Succeeded);
        // Frame 13 from the batch (read in order) = frame 13 in the editor (seeking).
        video.PreviewFrame = 13;
        using EvaluationCache cache = GraphEvaluator.Evaluate(graph);
        using Mat saved = Cv2.ImRead(Path.Combine(output.Folder!, "clip_13.png"), ImreadModes.Grayscale);
        Assert.Equal(0, Cv2.Norm(cache.GetImage(otsu.Id, ThresholdNodeBase.MaskPort)!, saved, NormTypes.L1));
        string[] csv = File.ReadAllLines(Path.Combine(output.Folder!, BatchPlan.CsvFileName));
        Assert.Contains("Video / Frame", csv[0]);
        Assert.StartsWith("clip.avi #5,ok", csv[2]);
    }

    [PythonFact]
    public async Task ExportedScript_ProcessesTheVideo_LikeTheAppsBatch()
    {
        Graph graph = Pipeline(out _, out OutputNode output, out _);
        BatchPlan plan = BatchPlan.TryCreate(graph.CreateSnapshot(), out _)!;
        await BatchRunner.RunAsync(plan);

        string script = Path.Combine(_folder, "pipeline.py");
        File.WriteAllText(script, PythonExporter.Export(graph, graph, [], NodeRegistry.CreateDefault()).Code);
        string results = Path.Combine(_folder, "python");
        (int exit, string printed) = PythonEnvironment.Run(PythonEnvironment.Executable!, [script, _video, "-o", results],
            TimeSpan.FromMinutes(2));

        Assert.True(exit == 0, printed);
        foreach (BatchItem item in plan.Items)
        {
            string name = Path.GetFileName(item.OutputPath);
            using Mat app = Cv2.ImRead(item.OutputPath, ImreadModes.Unchanged);
            using Mat python = Cv2.ImRead(Path.Combine(results, name), ImreadModes.Unchanged);
            Assert.False(python.Empty(), $"The script did not write {name}.\n{printed}");
            Assert.Equal(0, Cv2.Norm(app, python, NormTypes.L1));
        }
    }
}
