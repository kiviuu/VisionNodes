using OpenCvSharp;
using VisionNodes.Core.Algorithms;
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

    // ---- a video result: one film of all results ----

    private static List<Mat> ReadVideo(string path)
    {
        using var capture = new VideoCapture(path);
        Assert.True(capture.IsOpened(), $"'{path}' does not open as a video.");
        var frames = new List<Mat>();
        var frame = new Mat();
        while (capture.Read(frame) && !frame.Empty())
        {
            frames.Add(frame);
            frame = new Mat();
        }
        frame.Dispose();
        return frames;
    }

    [Fact]
    public async Task VideoResult_IsOneFilm_InTheOrderOfTheFrames_AtTheRealSpeed()
    {
        Graph graph = Pipeline(out VideoNode video, out OutputNode output, out OtsuThresholdNode otsu);
        output.Format = ResultFormat.MkvVideo; // lossless: every frame can be compared exactly

        BatchPlan plan = BatchPlan.TryCreate(graph.CreateSnapshot(), out string? error)!;
        Assert.Null(error);
        VideoExport export = plan.Video!;
        Assert.Equal(Path.Combine(output.Folder!, "clip.mkv"), export.FilePath); // {name} = the video's name, no frame number
        Assert.Equal(Fps / 4, export.FramesPerSecond, 6); // every 4th frame: the film keeps the real speed

        // Several workers finish in any order; the film must still be in the order of the frames.
        BatchSummary summary = await BatchRunner.RunAsync(plan, new BatchOptions { MaxParallelism = 4 });

        Assert.Equal(8, summary.Succeeded);
        Assert.Empty(Directory.GetFiles(output.Folder!, "*.png")); // no image files next to the film
        List<Mat> frames = ReadVideo(export.FilePath);
        Assert.Equal(plan.Items.Count, frames.Count);
        for (int i = 0; i < frames.Count; i++)
        {
            video.PreviewFrame = plan.Items[i].Frame!.Value;
            using EvaluationCache cache = GraphEvaluator.Evaluate(graph);
            using Mat expected = new();
            Cv2.CvtColor(cache.GetImage(otsu.Id, ThresholdNodeBase.MaskPort)!, expected, ColorConversionCodes.GRAY2BGR);
            Assert.True(Cv2.Norm(expected, frames[i], NormTypes.INF) == 0, $"Frame {i} of the film is not item {i}.");
        }
        frames.ForEach(f => f.Dispose());
        Assert.StartsWith("clip.avi #1,ok", File.ReadAllLines(Path.Combine(output.Folder!, BatchPlan.CsvFileName))[1]);
    }

    [Fact]
    public void VideoResult_FrameRateOfTheNode_WinsOverTheSource()
    {
        Graph graph = Pipeline(out _, out OutputNode output, out _);
        output.Format = ResultFormat.Mp4Video;
        output.FrameRate = 24;
        output.FileName = "{name}_masks";

        VideoExport export = BatchPlan.TryCreate(graph.CreateSnapshot(), out _)!.Video!;

        Assert.Equal(24, export.FramesPerSecond);
        Assert.Equal("clip_masks.mp4", Path.GetFileName(export.FilePath));
        Assert.Equal(VideoFormat.Mp4, export.Format);
    }

    [Fact]
    public void VideoResult_ThatWouldOverwriteTheSourceVideo_IsRefused()
    {
        Graph graph = Pipeline(out _, out OutputNode output, out _);
        output.Folder = _folder; // the source's folder, the source's name, the source's extension
        output.Format = ResultFormat.AviVideo;

        Assert.Null(BatchPlan.TryCreate(graph.CreateSnapshot(), out string? error));
        Assert.Contains("overwrite the source video", error);
    }

    [Fact]
    public async Task VideoResult_FromAnImageFolder_IsNamedAfterTheFolder()
    {
        string images = Directory.CreateDirectory(Path.Combine(_folder, "time lapse")).FullName;
        for (int i = 0; i < 3; i++)
        {
            using var image = new Mat(30, 40, MatType.CV_8UC3, Scalar.All(60 * i));
            ImageFile.Save(image, Path.Combine(images, $"t{i}.png"));
        }
        var graph = new Graph();
        var source = graph.AddNode(new ImageFolderNode { Folder = images });
        var output = graph.AddNode(new OutputNode { Folder = Path.Combine(_folder, "out"), Format = ResultFormat.AviVideo });
        Assert.True(graph.Connect(source.Id, ImageFolderNode.OutputPort, output.Id, OutputNode.InputPort).IsSuccess);

        BatchPlan plan = BatchPlan.TryCreate(graph.CreateSnapshot(), out string? error)!;
        Assert.Null(error);
        Assert.Equal("time lapse.avi", Path.GetFileName(plan.Video!.FilePath));
        Assert.Equal(BatchPlan.ImageFolderFrameRate, plan.Video.FramesPerSecond);
        await BatchRunner.RunAsync(plan);

        List<Mat> frames = ReadVideo(plan.Video.FilePath);
        Assert.Equal(3, frames.Count);
        frames.ForEach(f => f.Dispose());
    }

    [PythonFact]
    public async Task ExportedScript_WritesTheSameVideo_AsTheAppsBatch()
    {
        Graph graph = Pipeline(out _, out OutputNode output, out _);
        output.Format = ResultFormat.MkvVideo;
        BatchPlan plan = BatchPlan.TryCreate(graph.CreateSnapshot(), out _)!;
        await BatchRunner.RunAsync(plan);

        string script = Path.Combine(_folder, "pipeline.py");
        File.WriteAllText(script, PythonExporter.Export(graph, graph, [], NodeRegistry.CreateDefault()).Code);
        string results = Path.Combine(_folder, "python");
        (int exit, string printed) = PythonEnvironment.Run(PythonEnvironment.Executable!, [script, _video, "-o", results],
            TimeSpan.FromMinutes(2));

        Assert.True(exit == 0, printed);
        string pythonVideo = Path.Combine(results, "clip.mkv");
        Assert.True(File.Exists(pythonVideo), $"The script did not write clip.mkv. {printed}");
        using (var capture = new VideoCapture(pythonVideo))
        {
            Assert.Equal(plan.Video!.FramesPerSecond, capture.Fps, 3);
        }
        List<Mat> app = ReadVideo(plan.Video!.FilePath);
        List<Mat> python = ReadVideo(pythonVideo);
        Assert.Equal(app.Count, python.Count);
        for (int i = 0; i < app.Count; i++)
        {
            Assert.Equal(0, Cv2.Norm(app[i], python[i], NormTypes.INF));
        }
        app.Concat(python).ToList().ForEach(f => f.Dispose());
    }
    // ---- background subtraction (MOG2 / KNN) ----

    private static EvaluationCache EvaluateGraph(Graph graph) => GraphEvaluator.Evaluate(graph);

    [Theory]
    [InlineData(BackgroundMethod.Mog2)]
    [InlineData(BackgroundMethod.Knn)]
    public void Preview_WithBackground_FindsTheMovingSquare(BackgroundMethod method)
    {
        // Frame 20 after a warm-up of 20 frames: the square (x 20..39) has just moved there; its front edge was never
        // seen there before, the far right never had the square at all.
        var graph = new Graph();
        VideoNode video = graph.AddNode(new VideoNode { FilePath = _video, PreviewFrame = 20, Background = method, WarmUp = 20 });
        using EvaluationCache cache = EvaluateGraph(graph);
        Assert.True(cache.GetOutcome(video.Id)!.Status == NodeStatus.Succeeded, cache.GetOutcome(video.Id)!.Message);

        Mat moving = cache.GetImage(video.Id, VideoNode.MovingPort)!;
        Assert.Equal(MatType.CV_8UC1, moving.Type());
        Assert.Equal(255, moving.At<byte>(24, 38)); // the front edge of the square
        Assert.Equal(0, moving.At<byte>(24, 55)); // never anything there
        int count = Cv2.CountNonZero(moving);
        Assert.InRange(count, 20, 64 * 48 / 2); // something moves, not everything
        using var values = new Mat();
        Cv2.InRange(moving, Scalar.All(1), Scalar.All(254), values);
        Assert.Equal(0, Cv2.CountNonZero(values)); // a clean mask: 0 or 255, no shadow gray

        Mat background = cache.GetImage(video.Id, VideoNode.BackgroundPort)!;
        Assert.Equal(new Size(64, 48), background.Size());
        Assert.True(background.At<Vec3b>(24, 55).Item0 < 100); // the dark background, where the square never was
    }

    [Fact]
    public void Background_None_GivesNothingThere_AndTheNextNodeSaysWhy()
    {
        var graph = new Graph();
        VideoNode video = graph.AddNode(new VideoNode { FilePath = _video, PreviewFrame = 5 });
        var invert = graph.AddNode(new VisionNodes.Core.Nodes.Arithmetic.InvertNode());
        Assert.True(graph.Connect(video.Id, VideoNode.MovingPort, invert.Id, invert.Inputs[0].Id).IsSuccess);
        using EvaluationCache cache = EvaluateGraph(graph);

        Assert.Equal(NodeStatus.Succeeded, cache.GetOutcome(video.Id)!.Status);
        Assert.Null(cache.GetImage(video.Id, VideoNode.MovingPort));
        Assert.Contains("Background: None", cache.GetOutcome(invert.Id)!.Message);
    }

    private Graph MovingPipeline(BackgroundMethod method, out VideoNode video, out OutputNode output)
    {
        var graph = new Graph();
        video = graph.AddNode(new VideoNode { FilePath = _video, Step = 3, First = 12, Background = method, WarmUp = 10, History = 50 });
        output = graph.AddNode(new OutputNode { Folder = Path.Combine(_folder, "out-" + method), FileName = "{name}" });
        Assert.True(graph.Connect(video.Id, VideoNode.MovingPort, output.Id, OutputNode.InputPort).IsSuccess);
        return graph;
    }

    [Fact]
    public async Task Batch_WithBackground_LearnsFromEveryFrame_AndItsFirstFrameIsThePreviews()
    {
        Graph graph = MovingPipeline(BackgroundMethod.Mog2, out VideoNode video, out OutputNode output);
        BatchPlan plan = BatchPlan.TryCreate(graph.CreateSnapshot(), out string? error)!;
        Assert.Null(error);

        BatchSummary summary = await BatchRunner.RunAsync(plan, new BatchOptions { MaxParallelism = 3 });
        Assert.Equal(plan.Items.Count, summary.Succeeded);

        // The first wanted frame has the same history in both: the Warm-up frames before it.
        video.PreviewFrame = 12;
        using EvaluationCache cache = EvaluateGraph(graph);
        using Mat saved = Cv2.ImRead(Path.Combine(output.Folder!, "clip_12.png"), ImreadModes.Grayscale);
        Assert.Equal(0, Cv2.Norm(cache.GetImage(video.Id, VideoNode.MovingPort)!, saved, NormTypes.L1));
        // Later frames: the square is found at its new place (the model has learned the frames Step skipped).
        using Mat later = Cv2.ImRead(Path.Combine(output.Folder!, "clip_27.png"), ImreadModes.Grayscale);
        Assert.Equal(255, later.At<byte>(24, 45)); // frame 27: the square's front edge at x 46
    }

    [PythonTheory]
    [InlineData(BackgroundMethod.Mog2)]
    [InlineData(BackgroundMethod.Knn)]
    public async Task ExportedScript_SubtractsTheBackground_LikeTheAppsBatch(BackgroundMethod method)
    {
        Graph graph = MovingPipeline(method, out _, out _);
        BatchPlan plan = BatchPlan.TryCreate(graph.CreateSnapshot(), out _)!;
        await BatchRunner.RunAsync(plan);

        string script = Path.Combine(_folder, $"pipeline-{method}.py");
        File.WriteAllText(script, PythonExporter.Export(graph, graph, [], NodeRegistry.CreateDefault()).Code);
        string results = Path.Combine(_folder, "python-" + method);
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
