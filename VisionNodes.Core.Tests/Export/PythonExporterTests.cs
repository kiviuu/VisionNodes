using OpenCvSharp;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Export.Python;
using VisionNodes.Core.Groups;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.Conversion;
using VisionNodes.Core.Nodes.Filters;
using VisionNodes.Core.Nodes.IO;
using VisionNodes.Core.Nodes.Segmentation;
using VisionNodes.Core.Nodes.Thresholding;
using VisionNodes.Core.Help;
using VisionNodes.Core.Registry;

namespace VisionNodes.Core.Tests.Export;

/// <summary>The shape of an exported script: parameters, results, groups, the app's rules. No Python needed.</summary>
public class PythonExporterTests
{
    private static readonly NodeRegistry Registry = NodeRegistry.CreateDefault();

    /// <summary>Load image -> Grayscale -> Gaussian blur -> Otsu -> Connected components; Otsu -> Output.</summary>
    private sealed class Pipeline
    {
        public Graph Graph { get; } = new();
        public LoadImageNode Load { get; }
        public GrayscaleNode Gray { get; }
        public GaussianBlurNode Blur { get; }
        public OtsuThresholdNode Otsu { get; }
        public ConnectedComponentsNode Components { get; }
        public OutputNode Output { get; }

        public Pipeline(string? file = null)
        {
            Load = Graph.AddNode(new LoadImageNode { FilePath = file });
            Gray = Graph.AddNode(new GrayscaleNode());
            Blur = Graph.AddNode(new GaussianBlurNode { Sigma = 1.5 });
            Otsu = Graph.AddNode(new OtsuThresholdNode());
            Components = Graph.AddNode(new ConnectedComponentsNode());
            Output = Graph.AddNode(new OutputNode());
            Connect(Load, LoadImageNode.OutputPort, Gray, GrayscaleNode.InputPort);
            Connect(Gray, GrayscaleNode.OutputPort, Blur, GaussianBlurNode.InputPort);
            Connect(Blur, GaussianBlurNode.OutputPort, Otsu, ThresholdNodeBase.InputPort);
            Connect(Otsu, ThresholdNodeBase.MaskPort, Components, ConnectedComponentsNode.InputPort);
            Connect(Otsu, ThresholdNodeBase.MaskPort, Output, OutputNode.InputPort);
        }

        private void Connect(Node from, string output, Node to, string input) =>
            Assert.True(Graph.Connect(from.Id, output, to.Id, input).IsSuccess);

        public PythonExportResult Export(params Node[] selection) =>
            PythonExporter.Export(Graph, Graph, selection.Select(n => n.Id).ToList(), Registry);
    }

    [Fact]
    public void WholeGraph_LoadImageIsTheParameter_OutputAndNumbersAreReturned()
    {
        var p = new Pipeline(@"C:\photos\cells.png");

        string code = p.Export().Code;

        Assert.Contains("def pipeline(image):", code);
        Assert.Contains("\"output\": otsu_threshold_mask,", code);
        Assert.Contains("\"connected_components_objects\": connected_components_objects,", code); // a number, as in a batch run
        Assert.Contains("\"otsu_threshold_threshold\": otsu_threshold_threshold,", code);
        Assert.Contains("default=\"C:\\\\photos\\\\cells.png\"", code); // the Load node's file is the command line's default
        Assert.Contains("cv2.GaussianBlur(grayscale, (0, 0), 1.5)", code);
    }

    [Fact]
    public void Selection_WiresInAreParameters_WiresOutAreResults()
    {
        var p = new Pipeline();

        string code = p.Export(p.Blur, p.Otsu).Code;

        Assert.Contains("def pipeline(grayscale):", code); // named after the node it comes from
        Assert.Contains("\"otsu_threshold_mask\": otsu_threshold_mask,", code);
        Assert.DoesNotContain("\"gaussian_blur\"", code); // used inside the selection only
        Assert.DoesNotContain("_to_gray", code);
    }

    [Fact]
    public void UnconnectedInput_SkipsTheNode_AsTheAppDoes()
    {
        var graph = new Graph();
        var blur = graph.AddNode(new GaussianBlurNode());

        PythonExportResult result = PythonExporter.Export(graph, graph, [blur.Id], Registry);

        Assert.Contains("gaussian_blur = None", result.Code);
        Assert.Contains(result.Notes, n => n.Kind == PythonNoteKind.Warning && n.Message.Contains("no value"));
    }

    [Fact]
    public void BypassedNode_PassesItsInputOn()
    {
        var p = new Pipeline();
        Assert.True(p.Graph.TrySetBypassed(p.Blur.Id, true, out _));

        string code = p.Export().Code;

        Assert.Contains("gaussian_blur = grayscale", code);
        Assert.DoesNotContain("cv2.GaussianBlur", code);
    }

    [Fact]
    public void Groups_BecomeFunctions_NestedOnesToo()
    {
        var p = new Pipeline();
        GroupNode inner = Grouping.Group(p.Graph, [p.Blur.Id, p.Otsu.Id], "Segment");
        Grouping.Group(p.Graph, [p.Gray.Id, inner.Id], "Prepare and segment");

        string code = p.Export().Code;

        Assert.Contains("def segment(", code);
        Assert.Contains("def prepare_and_segment(", code);
        // The inner function is defined before the one that calls it.
        Assert.True(code.IndexOf("def segment(", StringComparison.Ordinal) < code.IndexOf("def prepare_and_segment(", StringComparison.Ordinal));
        Assert.Contains("= segment(", code);
        Assert.Contains("= prepare_and_segment(image)", code);
    }

    [Fact]
    public void InsideAGroup_TheGroupsInputsAreTheParameters()
    {
        var p = new Pipeline();
        GroupNode group = Grouping.Group(p.Graph, [p.Blur.Id, p.Otsu.Id], "Segment");

        string code = PythonExporter.Export(p.Graph, group.Inner, [], Registry).Code;

        Assert.Contains($"def pipeline({PythonCodeName(group.Inputs[0].DisplayName)}):", code);
        Assert.Contains("cv2.THRESH_OTSU", code);
    }

    [Fact]
    public void Names_NeverShadowFunctionsOrPython()
    {
        var p = new Pipeline();
        GroupNode group = Grouping.Group(p.Graph, [p.Blur.Id], "Gaussian blur"); // the function and the inner node share a name

        string code = p.Export().Code;

        Assert.Contains("def gaussian_blur(", code);
        Assert.Contains("gaussian_blur_2 = cv2.GaussianBlur(", code); // the inner node's variable steps aside
        Assert.DoesNotContain("\ninput = ", code);
    }

    [Fact]
    public void EveryAddableNode_HasAPythonTranslation()
    {
        Type[] handledByTheExporter = [typeof(LoadImageNode), typeof(ImageFolderNode), typeof(VideoNode), typeof(CameraNode), typeof(OutputNode), typeof(GroundTruthNode)];
        IEnumerable<string> missing = Registry.Nodes
            .Where(d => !d.IsHidden && !handledByTheExporter.Contains(d.NodeType))
            .Where(d => !PythonExporter.TranslatedNodeTypes.Contains(d.NodeType))
            .Select(d => d.TypeId);

        Assert.Empty(missing);
    }

    /// <summary>
    /// The help promises the versions the export was tested with and names every step that may differ: it must say
    /// what the code says (a contract like "every node has a help page").
    /// </summary>
    [Fact]
    public void Help_NamesTheTestedVersions_AndEveryStepThatMayDiffer()
    {
        using Stream stream = typeof(HelpPage).Assembly.GetManifestResourceStream("VisionNodes.Help._overview.md")!;
        string help = new StreamReader(stream).ReadToEnd();

        Assert.Contains($"Python {PythonExportVersions.Python}", help);
        Assert.Contains($"numpy {PythonExportVersions.Numpy}", help);
        Assert.Contains("opencv-contrib-python==4.14.0.94", help);
        foreach (Type type in PythonExporter.MayDiffer.Keys)
        {
            Assert.Contains(Registry.Nodes.Single(d => d.NodeType == type).DisplayName, help);
        }
        if (PythonExporter.MayDiffer.Count == 0)
        {
            Assert.Contains("At present there are none", help);
        }
    }

    [Fact]
    public void NothingSelectedOnAnEmptyLevel_IsAnError()
    {
        Assert.Throws<ArgumentException>(() => PythonExporter.Export(new Graph(), new Graph(), [], Registry));
    }

    private static string PythonCodeName(string text) => text.ToLowerInvariant().Replace(' ', '_');
}

/// <summary>Exported scripts run in Python, end to end: groups, bypass, the command line on a folder.</summary>
public class PythonExportEndToEndTests : IDisposable
{
    private static readonly NodeRegistry Registry = NodeRegistry.CreateDefault();
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "visionnodes-python-e2e", Guid.NewGuid().ToString("N"));

    public PythonExportEndToEndTests() => Directory.CreateDirectory(_folder);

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

    private string WriteImage(string name, int seed)
    {
        using var image = new Mat(60, 80, MatType.CV_8UC3, new Scalar(40, 50, 60));
        Cv2.Circle(image, new Point(20 + seed, 25), 12, new Scalar(220, 200, 180), -1);
        Cv2.Rectangle(image, new Rect(45, 10 + seed, 25, 18), new Scalar(200, 230, 90), -1);
        string path = Path.Combine(_folder, name);
        Cv2.ImWrite(path, image);
        return path;
    }

    [PythonFact]
    public void CommandLine_ProcessesAFolder_LikeTheAppsBatch()
    {
        string images = Path.Combine(_folder, "images");
        Directory.CreateDirectory(images);
        string first = WriteImage(Path.Combine("images", "a.png"), 0);
        WriteImage(Path.Combine("images", "b.png"), 5);

        // Load -> Gray -> [group: blur -> Otsu] -> Remove small objects (bypassed) -> Output, + Connected components.
        var graph = new Graph();
        var load = graph.AddNode(new LoadImageNode { FilePath = first });
        var gray = graph.AddNode(new GrayscaleNode());
        var blur = graph.AddNode(new GaussianBlurNode { Sigma = 2 });
        var otsu = graph.AddNode(new OtsuThresholdNode());
        var small = graph.AddNode(new RemoveSmallObjectsNode { MinimumArea = 50 });
        var components = graph.AddNode(new ConnectedComponentsNode());
        var output = graph.AddNode(new OutputNode { FileName = "{name}_mask" });
        Connect(graph, load, LoadImageNode.OutputPort, gray, GrayscaleNode.InputPort);
        Connect(graph, gray, GrayscaleNode.OutputPort, blur, GaussianBlurNode.InputPort);
        Connect(graph, blur, GaussianBlurNode.OutputPort, otsu, ThresholdNodeBase.InputPort);
        Connect(graph, otsu, ThresholdNodeBase.MaskPort, small, RemoveSmallObjectsNode.InputPort);
        Connect(graph, small, RemoveSmallObjectsNode.OutputPort, components, ConnectedComponentsNode.InputPort);
        Connect(graph, small, RemoveSmallObjectsNode.OutputPort, output, OutputNode.InputPort);
        Grouping.Group(graph, [blur.Id, otsu.Id], "Segment");
        Assert.True(graph.TrySetBypassed(small.Id, true, out _));

        string script = Path.Combine(_folder, "pipeline.py");
        File.WriteAllText(script, PythonExporter.Export(graph, graph, [], Registry).Code);
        string results = Path.Combine(_folder, "results");
        (int exit, string printed) = PythonEnvironment.Run(PythonEnvironment.Executable!, [script, images, "-o", results],
            TimeSpan.FromMinutes(2));

        Assert.True(exit == 0, printed);
        Assert.True(File.Exists(Path.Combine(results, "a_mask.png")), printed);
        Assert.True(File.Exists(Path.Combine(results, "b_mask.png")), printed);
        string csv = File.ReadAllText(Path.Combine(results, "measurements.csv"));
        Assert.StartsWith("file,", csv);

        // The first image's mask is exactly what the app computes for it.
        using EvaluationCache cache = GraphEvaluator.Evaluate(graph);
        Mat expected = cache.GetImage(small.Id, RemoveSmallObjectsNode.OutputPort)!;
        using Mat actual = Cv2.ImRead(Path.Combine(results, "a_mask.png"), ImreadModes.Grayscale);
        Assert.Equal(0, Cv2.Norm(expected, actual, NormTypes.L1));
        double objects = cache.GetNumber(components.Id, ConnectedComponentsNode.CountPort)!.Value;
        Assert.Contains("a.png," + objects.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture), csv);
    }

    [PythonFact]
    public void APythonNode_WithAnOptionalInputLeftOpen_GetsNone_InTheScriptToo()
    {
        Directory.CreateDirectory(Path.Combine(_folder, "images"));
        string first = WriteImage(Path.Combine("images", "a.png"), 0);
        Scripting.PythonNodeTestRuntime.Install();
        var graph = new Graph();
        var load = graph.AddNode(new LoadImageNode { FilePath = first });
        var python = graph.AddNode(Scripting.PythonNodeTestRuntime.Node("image: Image, mask: Mask? -> result: Image", """
            def process(image, mask):
                return 255 - image if mask is None else image
            """));
        var output = graph.AddNode(new OutputNode { FileName = "{name}_out" });
        Connect(graph, load, LoadImageNode.OutputPort, python, "image.image");
        Connect(graph, python, "result.image", output, OutputNode.InputPort);

        string script = Path.Combine(_folder, "optional.py");
        File.WriteAllText(script, PythonExporter.Export(graph, graph, [], Registry).Code);
        string results = Path.Combine(_folder, "results");
        (int exit, string printed) = PythonEnvironment.Run(PythonEnvironment.Executable!, [script, Path.Combine(_folder, "images"), "-o", results],
            TimeSpan.FromMinutes(2));

        Assert.True(exit == 0, printed);
        using EvaluationCache cache = GraphEvaluator.Evaluate(graph);
        Mat expected = cache.GetImage(python.Id, "result.image")!;
        using Mat actual = Cv2.ImRead(Path.Combine(results, "a_out.png"));
        Assert.Equal(0, Cv2.Norm(expected, actual, NormTypes.L1)); // inverted in both: the code got None for the mask
        using Mat original = Cv2.ImRead(first);
        Assert.NotEqual(0, Cv2.Norm(original, actual, NormTypes.L1));
    }

    [PythonFact]
    public void ScriptWithoutCommandLine_IsImportable_AndValidPython()
    {
        var graph = new Graph();
        var blur = graph.AddNode(new GaussianBlurNode());
        string script = Path.Combine(_folder, "only_function.py");
        File.WriteAllText(script, PythonExporter.Export(graph, graph, [blur.Id], Registry,
            new PythonExportOptions { IncludeCommandLine = false }).Code);

        (int exit, string printed) = PythonEnvironment.Run(PythonEnvironment.Executable!, ["-m", "py_compile", script],
            TimeSpan.FromMinutes(1));

        Assert.True(exit == 0, printed);
    }

    [PythonFact]
    public void NamesFromTheProjectFile_CannotBreakTheScript()
    {
        // A project file may name a group anything: backslashes (an escape in the docstring - "\N" alone is a
        // SyntaxError), a NUL byte (Python refuses a file containing one), line breaks, quotes, a trailing backslash.
        var graph = new Graph();
        var load = graph.AddNode(new LoadImageNode());
        var gray = graph.AddNode(new GrayscaleNode());
        var blur = graph.AddNode(new GaussianBlurNode());
        var otsu = graph.AddNode(new OtsuThresholdNode());
        Connect(graph, load, LoadImageNode.OutputPort, gray, GrayscaleNode.InputPort);
        Connect(graph, gray, GrayscaleNode.OutputPort, blur, GaussianBlurNode.InputPort);
        Connect(graph, blur, GaussianBlurNode.OutputPort, otsu, ThresholdNodeBase.InputPort);
        Grouping.Group(graph, [blur.Id, otsu.Id], "C:\\new\\N \\x1 \0 \"\"\" line\nbreak \\");
        string script = Path.Combine(_folder, "odd_names.py");
        File.WriteAllText(script, PythonExporter.Export(graph, graph, [], Registry).Code);

        (int exit, string printed) = PythonEnvironment.Run(PythonEnvironment.Executable!, ["-m", "py_compile", script],
            TimeSpan.FromMinutes(1));

        Assert.True(exit == 0, printed);
    }

    private static void Connect(Graph graph, Node from, string output, Node to, string input) =>
        Assert.True(graph.Connect(from.Id, output, to.Id, input).IsSuccess);
}
