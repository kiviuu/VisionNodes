using OpenCvSharp;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.Conversion;
using VisionNodes.Core.Nodes.Geometry;
using VisionNodes.Core.Nodes.Thresholding;
using VisionNodes.Core.Nodes.Filters;
using VisionNodes.Core.Nodes.IO;
using VisionNodes.Core.Nodes.Noise;
using VisionNodes.Core.Nodes.Segmentation;
using VisionNodes.Core.Registry;
using VisionNodes.Core.Serialization;
using VisionNodes.Core.Templates;

namespace VisionNodes.Core.Tests.Templates;

public sealed class TemplatesTests : IDisposable
{
    private static readonly NodeRegistry Registry = NodeRegistry.CreateDefault();

    // A fresh, empty folder per test class instance (xUnit creates one instance per test).
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "vn-templates-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    /// <summary>Load image (with a file) -> Gaussian blur (sigma 3) -> Output, at some canvas positions.</summary>
    private static (GraphDocument Project, Guid Load, Guid Blur, Guid Output) Project()
    {
        var graph = new Graph();
        var load = graph.AddNode(new LoadImageNode { FilePath = Path.Combine(Path.GetTempPath(), "photo.png") });
        var blur = graph.AddNode(new GaussianBlurNode { Sigma = 3 });
        var output = graph.AddNode(new OutputNode());
        graph.Connect(load.Id, LoadImageNode.OutputPort, blur.Id, GaussianBlurNode.InputPort);
        graph.Connect(blur.Id, GaussianBlurNode.OutputPort, output.Id, OutputNode.InputPort);
        var positions = new Dictionary<Guid, NodePosition>
        {
            [load.Id] = new(300, 200), [blur.Id] = new(560, 240), [output.Id] = new(820, 200)
        };
        return (GraphSerializer.ToDocument(graph, Registry, projectDirectory: null, positions), load.Id, blur.Id, output.Id);
    }

    /// <summary>A template of the whole <see cref="Project"/> (ONE project: its ids must match the selection).</summary>
    private static PipelineTemplate Template(string name, string description = "")
    {
        GraphDocument project = Project().Project;
        return TemplateFactory.Create(name, description, project, project.Nodes.Select(n => n.Id).ToHashSet(), Registry);
    }

    // ---- TemplateFactory ----

    [Fact]
    public void Create_KeepsParametersAndWires_DropsFilesAndTheOutput()
    {
        (GraphDocument project, Guid load, Guid blur, Guid output) = Project();

        PipelineTemplate template = TemplateFactory.Create(" Blur it ", "desc", project, new HashSet<Guid> { load, blur, output }, Registry);

        Assert.Equal("Blur it", template.Name); // trimmed
        Assert.Equal(2, template.NodeCount);    // no Output
        Assert.Single(template.Graph.Connections); // load -> blur; the wire to Output is gone with it
        Assert.DoesNotContain(template.Graph.Nodes, n => n.Id == load || n.Id == blur); // fresh ids

        // Loading it back: the blur kept its sigma, the Load image node has no file.
        GraphLoadResult loaded = GraphSerializer.FromDocument(template.Graph, Registry, projectDirectory: null);
        Assert.Empty(loaded.Warnings);
        Assert.Null(loaded.Graph.Nodes.OfType<LoadImageNode>().Single().FilePath);
        Assert.Equal(3, loaded.Graph.Nodes.OfType<GaussianBlurNode>().Single().Sigma);
    }

    [Fact]
    public void Create_MovesTheTopLeftNodeToTheOrigin()
    {
        PipelineTemplate template = Template("Blur it");

        Assert.Equal((0.0, 0.0), GraphFragments.TopLeft(template.Graph));
        Assert.Contains(template.Graph.Nodes, n => n is { X: 260, Y: 40 }); // the blur, relative to the load node
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Create_RejectsAnEmptyName(string name)
    {
        (GraphDocument project, Guid load, _, _) = Project();
        Assert.Throws<ArgumentException>(() => TemplateFactory.Create(name, "", project, new HashSet<Guid> { load }, Registry));
    }

    [Fact]
    public void Create_RejectsASelectionWithOnlyTheOutput()
    {
        (GraphDocument project, _, _, Guid output) = Project();
        Assert.Throws<ArgumentException>(() => TemplateFactory.Create("Out", "", project, new HashSet<Guid> { output }, Registry));
    }

    // ---- UserTemplateStore ----

    [Fact]
    public void Store_SavesAndLoads_SortedByName()
    {
        var store = new UserTemplateStore(_folder);
        Assert.Empty(store.LoadAll()); // the folder does not even exist yet

        store.Save(Template("Zeta", "last"));
        store.Save(Template("alpha", "first"));

        IReadOnlyList<PipelineTemplate> all = store.LoadAll();
        Assert.Equal(["alpha", "Zeta"], all.Select(t => t.Name));
        Assert.Equal("first", all[0].Description);
        Assert.Equal(2, all[0].NodeCount);
        Assert.False(all[0].IsBuiltIn);
    }

    [Fact]
    public void Store_SavingTheSameName_ReplacesIt_IgnoringCase()
    {
        var store = new UserTemplateStore(_folder);
        store.Save(Template("Blur", "old"));

        store.Save(Template("BLUR", "new"));

        PipelineTemplate only = Assert.Single(store.LoadAll());
        Assert.Equal(("BLUR", "new"), (only.Name, only.Description));
        Assert.Single(Directory.GetFiles(_folder)); // overwritten, not a second file
    }

    [Fact]
    public void Store_Rename_MovesTheTemplate_AndRefusesATakenName()
    {
        var store = new UserTemplateStore(_folder);
        store.Save(Template("First"));
        store.Save(Template("Second"));

        store.Rename("First", "Renamed");
        Assert.Equal(["Renamed", "Second"], store.LoadAll().Select(t => t.Name));
        Assert.Equal(2, Directory.GetFiles(_folder).Length);

        Assert.Throws<InvalidOperationException>(() => store.Rename("Renamed", "second")); // taken (case ignored)
        store.Rename("Second", "SECOND"); // only the case: allowed, still one file
        Assert.Equal(["Renamed", "SECOND"], store.LoadAll().Select(t => t.Name));
        Assert.Equal(2, Directory.GetFiles(_folder).Length);
    }

    [Fact]
    public void Store_Delete_RemovesTheFile()
    {
        var store = new UserTemplateStore(_folder);
        store.Save(Template("Gone"));

        Assert.True(store.Delete("gone"));
        Assert.False(store.Delete("gone"));
        Assert.Empty(store.LoadAll());
    }

    [Fact]
    public void Store_NamesThatAreBadFileNames_StillGetTheirOwnFiles()
    {
        var store = new UserTemplateStore(_folder);
        store.Save(Template("in/out"));
        store.Save(Template("in_out")); // the same "safe" file name -> a second, numbered file

        Assert.Equal(["in/out", "in_out"], store.LoadAll().Select(t => t.Name));
    }

    [Fact]
    public void Store_SkipsABrokenFile_WithAWarning()
    {
        var store = new UserTemplateStore(_folder);
        store.Save(Template("Good"));
        File.WriteAllText(Path.Combine(_folder, "broken" + UserTemplateStore.Extension), "{ not json");

        var warnings = new List<string>();
        Assert.Equal(["Good"], store.LoadAll(warnings).Select(t => t.Name));
        Assert.Contains(warnings, w => w.StartsWith("broken"));
    }

    // ---- built-in templates ----

    [Fact]
    public void BuiltIns_HaveUniqueNames_AndLoadWithoutWarnings()
    {
        IReadOnlyList<PipelineTemplate> builtIns = BuiltInTemplates.Create(Registry);

        Assert.Equal(builtIns.Count, builtIns.Select(t => t.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        foreach (PipelineTemplate template in builtIns)
        {
            Assert.True(template.IsBuiltIn);
            Assert.True(template.NodeCount > 0 && template.Width > 0 && template.Height > 0, template.Name);
            GraphLoadResult loaded = GraphSerializer.FromDocument(template.Graph, Registry, projectDirectory: null);
            Assert.Empty(loaded.Warnings);
            // Every wire of the template is in the loaded graph: none was rejected.
            Assert.Equal(template.Graph.Connections.Count, loaded.Graph.Connections.Count);
            Assert.DoesNotContain(loaded.Graph.Nodes, n => n is OutputNode);
        }
    }

    [Fact]
    public void RemoveHair_FillsTheHairs_AndLeavesTheLesion()
    {
        // Skin with a brown lesion (wider than the black-hat element) and three dark hairs across both.
        using var photo = new Mat(160, 200, MatType.CV_8UC3, new Scalar(150, 170, 215));
        Cv2.Circle(photo, new Point(100, 80), 40, new Scalar(60, 80, 120), -1);
        using var hairs = new Mat(photo.Size(), MatType.CV_8UC1, Scalar.All(0));
        Cv2.Line(hairs, new Point(10, 20), new Point(190, 140), Scalar.All(255), 2);
        Cv2.Line(hairs, new Point(30, 150), new Point(170, 10), Scalar.All(255), 2);
        Cv2.Line(hairs, new Point(5, 90), new Point(195, 70), Scalar.All(255), 1);
        using var hairy = photo.Clone();
        hairy.SetTo(new Scalar(30, 30, 40), hairs);

        PipelineTemplate template = BuiltInTemplates.Create(Registry).Single(t => t.Name.StartsWith("Remove hair", StringComparison.Ordinal));
        Graph graph = GraphSerializer.FromDocument(template.Graph, Registry, projectDirectory: null).Graph;
        var source = new PhotoNode(hairy);
        graph.AddNode(source);
        Node gray = graph.Nodes.OfType<GrayscaleNode>().Single();
        Node inpaint = graph.Nodes.OfType<InpaintNode>().Single();
        Assert.True(graph.Connect(source.Id, "out", gray.Id, GrayscaleNode.InputPort).IsSuccess);
        Assert.True(graph.Connect(source.Id, "out", inpaint.Id, InpaintNode.ImagePort).IsSuccess);

        using EvaluationCache cache = GraphEvaluator.Evaluate(graph);
        Mat cleaned = cache.GetImage(inpaint.Id, InpaintNode.OutputPort)!;

        // Where the hairs were, the result is close to what lies under them; the lesion keeps its colour.
        Assert.True(MeanDifference(cleaned, photo, hairs) < 20, $"hair pixels off by {MeanDifference(cleaned, photo, hairs):0.0}");
        Assert.True(MeanDifference(hairy, photo, hairs) > 100, "the hairs really were dark");
        using var lesion = new Mat(photo.Size(), MatType.CV_8UC1, Scalar.All(0));
        Cv2.Circle(lesion, new Point(100, 80), 30, Scalar.All(255), -1);
        using var lesionOnly = new Mat();
        Cv2.Subtract(lesion, hairs, lesionOnly);
        Assert.True(MeanDifference(cleaned, photo, lesionOnly) < 3, "the lesion itself is not touched");
    }

    [Fact]
    public void LesionOutline_FindsTheLesion_ThreeWays()
    {
        // Skin with texture, a dark, more saturated lesion of irregular shape with a soft edge, hairs across it.
        // 640 x 480: the template's Resize leaves it as it is.
        using var lesion = new Mat(480, 640, MatType.CV_8UC1, Scalar.All(0));
        Cv2.Ellipse(lesion, new RotatedRect(new Point2f(330, 236), new Size2f(300, 200), 20), Scalar.All(255), -1);
        Cv2.Circle(lesion, new Point(430, 190), 64, Scalar.All(255), -1);
        using var photo = new Mat(lesion.Size(), MatType.CV_8UC3, new Scalar(150, 170, 215));
        photo.SetTo(new Scalar(55, 75, 120), lesion);
        Cv2.GaussianBlur(photo, photo, new Size(0, 0), 6);
        using var texture = new Mat(lesion.Size(), MatType.CV_8UC3);
        Cv2.Randu(texture, Scalar.All(0), Scalar.All(24));
        Cv2.Add(photo, texture, photo);
        Cv2.Subtract(photo, Scalar.All(12), photo);
        using var hairs = new Mat(lesion.Size(), MatType.CV_8UC1, Scalar.All(0));
        Cv2.Line(hairs, new Point(40, 60), new Point(600, 420), Scalar.All(255), 3);
        Cv2.Line(hairs, new Point(120, 460), new Point(500, 10), Scalar.All(255), 3);
        Cv2.Line(hairs, new Point(0, 260), new Point(639, 200), Scalar.All(255), 2);
        photo.SetTo(new Scalar(25, 25, 35), hairs);
        // A red stain in a corner, more saturated than the lesion: a threshold on the saturation takes it too, and
        // only "the object nearest to the middle" leaves it out.
        using var stain = new Mat(lesion.Size(), MatType.CV_8UC1, Scalar.All(0));
        Cv2.Circle(stain, new Point(20, 460), 70, Scalar.All(255), -1);
        photo.SetTo(new Scalar(40, 60, 200), stain);

        PipelineTemplate template = BuiltInTemplates.Create(Registry).Single(t => t.Name.StartsWith("Skin lesion outline", StringComparison.Ordinal));
        Graph graph = GraphSerializer.FromDocument(template.Graph, Registry, projectDirectory: null).Graph;
        var source = new PhotoNode(photo);
        graph.AddNode(source);
        // One open end: Resize.
        Node resize = graph.Nodes.OfType<ResizeNode>().Single();
        Assert.True(graph.Connect(source.Id, "out", resize.Id, ResizeNode.InputPort).IsSuccess);

        using EvaluationCache cache = GraphEvaluator.Evaluate(graph);
        Assert.All(graph.Nodes, n => Assert.NotEqual(NodeStatus.Failed, cache.GetOutcome(n.Id)!.Status));
        Node otsu = graph.Nodes.OfType<OtsuThresholdNode>().Single();
        Node snake = graph.Nodes.OfType<ActiveContourNode>().Single();
        Node levelSet = graph.Nodes.OfType<LevelSetNode>().Single();
        // Each Select labels by the method upstream of it: follow the first inputs (Select <- components <- ...).
        Node SelectAfter(Node method) => graph.Nodes.OfType<SelectLabelsNode>().Single(select =>
        {
            Node? node = select;
            while (node is not null && node != method)
            {
                Connection? feeding = node.Inputs.Count == 0 ? null : graph.GetInputConnection(node.Id, node.Inputs[0].Id);
                node = feeding is null ? null : graph.Nodes.Single(n => n.Id == feeding.SourceNodeId);
            }
            return node == method;
        });

        // The threshold alone takes the stain as well; the object nearest to the middle is the lesion.
        double rawIoU = IoU(cache.GetImage(otsu.Id, ThresholdNodeBase.MaskPort)!, lesion);
        Assert.True(rawIoU < 0.85, $"the stain should be in Otsu's mask, IoU {rawIoU:0.000}");
        double otsuIoU = IoU(cache.GetImage(SelectAfter(otsu).Id, SelectLabelsNode.OutputPort)!, lesion);
        double snakeIoU = IoU(cache.GetImage(snake.Id, ActiveContourNode.MaskPort)!, lesion);
        double levelSetIoU = IoU(cache.GetImage(SelectAfter(levelSet).Id, SelectLabelsNode.OutputPort)!, lesion);
        Assert.True(otsuIoU > 0.85, $"Otsu IoU {otsuIoU:0.000}");
        Assert.True(snakeIoU > 0.85, $"snake IoU {snakeIoU:0.000}");
        Assert.True(levelSetIoU > 0.85, $"level set IoU {levelSetIoU:0.000}");
    }

    private static double IoU(Mat a, Mat b)
    {
        using var both = new Mat();
        using var any = new Mat();
        Cv2.BitwiseAnd(a, b, both);
        Cv2.BitwiseOr(a, b, any);
        return (double)Cv2.CountNonZero(both) / Cv2.CountNonZero(any);
    }

    /// <summary>The mean absolute difference over the channels, where the mask is set.</summary>
    private static double MeanDifference(Mat a, Mat b, Mat mask)
    {
        using var difference = new Mat();
        Cv2.Absdiff(a, b, difference);
        Scalar mean = Cv2.Mean(difference, mask);
        return (mean.Val0 + mean.Val1 + mean.Val2) / 3;
    }

    private sealed class PhotoNode : Node
    {
        private readonly Mat _photo;

        public PhotoNode(Mat photo)
        {
            _photo = photo;
            AddOutput("out", "Image", PortType.Image);
        }

        protected override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken) =>
            _photo.CopyTo(outputs.CreateImage("out"));
    }
}
