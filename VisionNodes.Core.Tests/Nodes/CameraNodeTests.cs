using OpenCvSharp;
using VisionNodes.Core.Algorithms;
using VisionNodes.Core.Batch;
using VisionNodes.Core.Export.Python;
using VisionNodes.Core.IO;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.Conversion;
using VisionNodes.Core.Nodes.IO;
using VisionNodes.Core.Registry;
using VisionNodes.Core.Tests.Export;

namespace VisionNodes.Core.Tests.Nodes;

/// <summary>
/// The camera without a camera: CameraFeed reads any VideoCapture, so a video file stands in for the device. No test
/// opens a real camera - it would switch on the camera of whoever runs the tests.
/// </summary>
public sealed class CameraNodeTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "visionnodes-camera", Guid.NewGuid().ToString("N"));
    private readonly string _video;

    public CameraNodeTests()
    {
        Directory.CreateDirectory(_folder);
        _video = Path.Combine(_folder, "clip.avi");
        using var writer = new VideoWriter(_video, FourCC.MJPG, 10, new Size(64, 48));
        for (int i = 0; i < 20; i++)
        {
            using var frame = new Mat(48, 64, MatType.CV_8UC3, Scalar.All(10 * i));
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

    [Fact]
    public void Feed_GivesACopyOfTheNewestFrame_AlsoAfterTheSourceEnded()
    {
        using var feed = new CameraFeed(() => new VideoCapture(_video), TimeSpan.FromSeconds(5));

        using Mat first = feed.GetFrame(TimeSpan.FromSeconds(10), CancellationToken.None);
        Assert.Equal(new Size(64, 48), first.Size());

        // A file ends quickly (a camera does not): the feed stops, the last frame stays available.
        SpinWait.SpinUntil(() => !feed.IsRunning, TimeSpan.FromSeconds(10));
        Assert.False(feed.IsRunning);
        using Mat last = feed.GetFrame(TimeSpan.FromSeconds(1), CancellationToken.None);
        Assert.True(feed.FrameNumber >= 15); // read through the whole clip (MJPEG: every frame decodes)
        Assert.True(last.At<Vec3b>(0, 0).Item0 >= 150);
        Assert.NotSame(first, last);
    }

    [Fact]
    public async Task Feed_WithBackground_GivesEachPictureItsMovingObjects()
    {
        // The source opens only after the request is in, so the model sees the clip from its first frame (a file is
        // read in a blink; a real camera would not be that fast).
        using var opened = new ManualResetEventSlim();
        using var feed = new CameraFeed(() =>
        {
            opened.Wait(TimeSpan.FromSeconds(10));
            return new VideoCapture(_video);
        }, TimeSpan.FromSeconds(5));
        var settings = new BackgroundSettings(BackgroundMethod.Mog2, 50, 0, ShadowHandling.Ignored);
        // The request on a thread of its own (a busy thread pool may start a queued task only much later), and the
        // source opened only once the request is being made: otherwise the short clip may be read to its end before
        // the request says it wants a model, and the picture comes without one.
        using var calling = new ManualResetEventSlim();
        Task<CameraPicture> request = Task.Factory.StartNew(() =>
        {
            calling.Set();
            return feed.GetPicture(TimeSpan.FromSeconds(10), settings, CancellationToken.None);
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        Assert.True(calling.Wait(TimeSpan.FromSeconds(10)));
        await Task.Delay(100); // the few instructions from the signal into GetPicture
        opened.Set();

        using CameraPicture picture = await request;
        Assert.NotNull(picture.Moving);
        Assert.NotNull(picture.Background);
        Assert.Equal(picture.Image.Size(), picture.Moving!.Size());
        Assert.Equal(MatType.CV_8UC1, picture.Moving.Type());

        // Without background subtraction there is no mask - and the feed drops its model.
        using CameraPicture plain = feed.GetPicture(TimeSpan.FromSeconds(10), null, CancellationToken.None);
        Assert.Null(plain.Moving);
    }

    [Fact]
    public void Feed_ThatCannotOpen_SaysWhy()
    {
        using var feed = new CameraFeed(() => new VideoCapture(Path.Combine(_folder, "missing.avi")), TimeSpan.FromSeconds(5));

        var error = Assert.Throws<InvalidOperationException>(() => feed.GetFrame(TimeSpan.FromSeconds(10), CancellationToken.None));
        Assert.Contains("cannot be opened", error.Message);
    }

    [Fact]
    public void Diagnostics_NameTheCamerasThatOpen_AndThePermission()
    {
        Assert.StartsWith("No other camera opens either (tried 0-4).", CameraDiagnostics.Describe(0, [], "Hint."));
        Assert.Contains("Set Camera to 1", CameraDiagnostics.Describe(0, [1], "Hint."));
        Assert.Contains("do open: 0, 2", CameraDiagnostics.Describe(1, [0, 2], "Hint."));
        Assert.EndsWith("Hint.", CameraDiagnostics.Describe(0, [1], "Hint."));
        Assert.NotEmpty(CameraDiagnostics.PermissionHint()); // the text depends on the system the tests run on
    }

    [Fact]
    public void Diagnostics_OnLinux_TellMissing_FromForbidden()
    {
        Assert.Contains("is the camera connected", CameraDiagnostics.DescribeLinux(0, new Dictionary<int, bool>()));
        Assert.Contains("'video' group", CameraDiagnostics.DescribeLinux(0, new Dictionary<int, bool> { [0] = false }));
        Assert.Contains("There is no /dev/video2. Camera devices: 0, 1",
            CameraDiagnostics.DescribeLinux(2, new Dictionary<int, bool> { [1] = true, [0] = true }));
        Assert.Contains("metadata device", CameraDiagnostics.DescribeLinux(1, new Dictionary<int, bool> { [0] = true, [1] = true }));
    }

    [Fact]
    public void BatchRun_RefusesACamera()
    {
        var graph = new Graph();
        graph.AddNode(new ImageFolderNode { Folder = _folder });
        graph.AddNode(new CameraNode());
        graph.AddNode(new OutputNode { Folder = Path.Combine(_folder, "out") });

        Assert.Null(BatchPlan.TryCreate(graph.CreateSnapshot(), out string? error));
        Assert.Contains("Camera", error);
    }

    [Fact]
    public void NextFrame_RecomputesTheNode_WithoutChangingAParameter()
    {
        var camera = new CameraNode();
        long before = camera.Version;
        camera.NextFrame();
        Assert.NotEqual(before, camera.Version);
    }

    [Fact]
    public void IsOfferedAgain_AsAnExperimentalNode()
    {
        NodeDescriptor camera = NodeRegistry.CreateDefault().Find("io.camera")!;

        Assert.False(camera.IsHidden);
        Assert.True(camera.IsExperimental);
    }

    [Fact]
    public void FrameRate_GoesFrom0To30_InStepsOf5_And20ByDefault()
    {
        ParameterDescriptor frameRate = NodeRegistry.CreateDefault().Find("io.camera")!.Parameters
            .Single(p => p.Name == nameof(CameraNode.FrameRate));

        Assert.Equal((0, 30, 5), (frameRate.Min, frameRate.Max, frameRate.Step));
        Assert.Equal(20, new CameraNode().FrameRate);
    }

    [Fact]
    public void ChangingTheFrameRate_ComputesTheNodeAgain()
    {
        // That evaluation is what starts the frames again after Frame rate 0 (EditorViewModel.ScheduleLiveFrame).
        var camera = new CameraNode();
        long before = camera.Version;
        camera.FrameRate = 0;
        Assert.NotEqual(before, camera.Version);
    }

    private static string Export()
    {
        var graph = new Graph();
        var camera = graph.AddNode(new CameraNode { Device = 1, Width = 640, Height = 480 });
        var gray = graph.AddNode(new GrayscaleNode());
        var output = graph.AddNode(new OutputNode());
        Assert.True(graph.Connect(camera.Id, CameraNode.OutputPort, gray.Id, GrayscaleNode.InputPort).IsSuccess);
        Assert.True(graph.Connect(gray.Id, GrayscaleNode.OutputPort, output.Id, OutputNode.InputPort).IsSuccess);
        return PythonExporter.Export(graph, graph, [], NodeRegistry.CreateDefault()).Code;
    }

    [Fact]
    public void PythonExport_RunsLive_OnTheCamera()
    {
        string code = Export();

        Assert.Contains("def pipeline(image)", code);
        Assert.Contains("parser.add_argument(\"--camera\", type=int, default=1", code);
        Assert.Contains("capture = _open_camera(args.camera, args.width, args.height)", code);
        Assert.Contains("cv2.imshow(", code);
    }

    [Fact]
    public void PythonExport_HasTheFrameRate_AsFps()
    {
        string code = Export(); // a camera with the default Frame rate, 20

        Assert.Contains("parser.add_argument(\"--fps\", type=int, default=20,", code);
        Assert.Contains("import time", code);
        Assert.Contains("capture.grab()", code); // frames between are dropped, not queued
    }

    /// <summary>The live loop cannot run without a camera, but Python can at least compile it.</summary>
    [PythonFact]
    public void PythonExport_Compiles()
    {
        string script = Path.Combine(_folder, "live.py");
        File.WriteAllText(script, Export());
        (int exit, string printed) = PythonEnvironment.Run(PythonEnvironment.Executable!, ["-m", "py_compile", script],
            TimeSpan.FromMinutes(1));
        Assert.True(exit == 0, printed);
    }
}
