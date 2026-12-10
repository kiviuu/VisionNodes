using VisionNodes.Core.Batch;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.Analysis;
using VisionNodes.Core.Nodes.Detection;
using VisionNodes.Core.Nodes.IO;
using VisionNodes.Core.Nodes.Scripting;
using VisionNodes.Core.Nodes.Utility;
using VisionNodes.Core.Registry;
using VisionNodes.Core.Serialization;
using VisionNodes.Core.Tests.Export;
using VisionNodes.Core.Tests.Scripting;

namespace VisionNodes.Core.Tests.Examples;

/// <summary>
/// The example projects in examples/ must keep opening and working: a renamed parameter or port would otherwise
/// break them silently (they are JSON, the compiler does not see them).
/// </summary>
public sealed class ExampleProjectTests
{
    private static readonly string Examples = Path.Combine(RepositoryRoot(), "examples");

    // ---- nuclei: Otsu + watershed on 16-bit microscopy images, batch + data set ----

    [Fact]
    public async Task Nuclei_Loads_WithoutWarnings_AndPlansABatchOverAllImages()
    {
        string folder = Path.Combine(Examples, "nuclei");
        Graph graph = await Load("nuclei", "nuclei.vnproj");

        // Relative paths in the file -> absolute paths next to the project after loading.
        Assert.Equal(Path.Combine(folder, "images"), graph.Nodes.OfType<ImageFolderNode>().Single().Folder);

        BatchPlan? plan = BatchPlan.TryCreate(graph.CreateSnapshot(), out string? error);
        Assert.True(plan is not null, error);
        Assert.Equal(20, plan.Items.Count);
        Assert.NotNull(plan.Dataset);
    }

    [Fact]
    public async Task Nuclei_FindsAboutAsManyNucleiAsTheGroundTruth()
    {
        Graph graph = await Load("nuclei", "nuclei.vnproj");

        using EvaluationCache cache = GraphEvaluator.Evaluate(graph); // the preview image: u2os_01

        AssertAllSucceeded(graph, cache);
        // u2os_01 has 156 nuclei in the ground truth; the classic pipeline merges a few touching ones (and the
        // ground truth counts some cut ones at the edges). A range, so small tuning does not break the test,
        // but a broken pipeline (no split, or no 16-bit stretch: an almost black image) does.
        Node features = graph.Nodes.OfType<ObjectFeaturesNode>().Single();
        Assert.InRange(cache.GetNumber(features.Id, ObjectFeaturesNode.CountPort) ?? 0, 120, 170);
    }

    // ---- skin lesion: three outlines (Otsu, snake, level set) scored against ISIC ground truth ----

    [Fact]
    public async Task SkinLesion_Loads_WithoutWarnings_AndPlansABatchOverAllPhotos()
    {
        string folder = Path.Combine(Examples, "skin-lesion");
        Graph graph = await Load("skin-lesion", "skin-lesion.vnproj");

        Assert.Equal(Path.Combine(folder, "images"), graph.Nodes.OfType<ImageFolderNode>().Single().Folder);
        GroundTruthNode truth = graph.Nodes.OfType<GroundTruthNode>().Single();
        Assert.Equal(Path.Combine(folder, "ground-truth"), truth.Folder);
        BatchPlan? plan = BatchPlan.TryCreate(graph.CreateSnapshot(), out string? error);
        Assert.True(plan is not null, error);
        Assert.Equal(15, plan.Items.Count);
        // Every photo has its mask, under the name the Ground truth node looks for.
        Assert.All(plan.Items, item => Assert.True(File.Exists(Path.Combine(folder, "ground-truth",
            Path.GetFileNameWithoutExtension(item.SourcePath) + "_segmentation.png")), item.SourcePath));
    }

    /// <summary>
    /// A batch run over two of the photos, as the README describes it: the measurements CSV holds Evaluate #1 (Otsu),
    /// #2 (snake) and #3 (level set) per photo. ISIC_0022221 has dozens of specks and saturated skin at its edges:
    /// with only the object nearest to the middle kept, every method finds exactly the one lesion there (no wrong
    /// object - F1 = 1), as on the easy ISIC_0036240.
    /// </summary>
    [Fact]
    public async Task SkinLesion_BatchRun_ScoresTheThreeOutlines()
    {
        Graph graph = await Load("skin-lesion", "skin-lesion.vnproj");
        string output = Path.Combine(Path.GetTempPath(), "visionnodes-skin-lesion", Guid.NewGuid().ToString("N"));
        graph.Nodes.OfType<ImageFolderNode>().Single().Filter = "ISIC_0022221.jpg;ISIC_0036240.jpg";
        graph.Nodes.OfType<OutputNode>().Single().Folder = output;
        try
        {
            BatchPlan plan = BatchPlan.TryCreate(graph.CreateSnapshot(), out string? error)!;
            Assert.Null(error);
            BatchSummary summary = await BatchRunner.RunAsync(plan);
            Assert.Equal(2, summary.Succeeded);

            string[] csv = File.ReadAllLines(Path.Combine(output, BatchPlan.CsvFileName));
            string[] header = csv[0].Split(',');
            Dictionary<string, string[]> rows = csv.Skip(1).Select(line => line.Split(','))
                .ToDictionary(cells => Path.GetFileNameWithoutExtension(cells[0]));
            double Value(string photo, int method, string port) => double.Parse(
                rows[photo][Array.IndexOf(header, $"Evaluate segmentation #{method} / {port}")], System.Globalization.CultureInfo.InvariantCulture);

            Assert.All(new[] { 1, 2, 3 }, method => Assert.True(Value("ISIC_0036240", method, "Dice") > 0.9, $"method {method}"));
            Assert.All(new[] { 1, 2, 3 }, method =>
            {
                Assert.Equal(0, Value("ISIC_0022221", method, "Wrong"));
                Assert.Equal(1, Value("ISIC_0022221", method, "F1"));
                Assert.True(Value("ISIC_0022221", method, "Dice") > 0.85, $"method {method}");
            });
        }
        finally
        {
            if (Directory.Exists(output))
            {
                Directory.Delete(output, recursive: true);
            }
        }
    }

    // ---- fingerprint: OpenCV nodes only, minutiae by hit-or-miss on the skeleton ----

    [Fact]
    public async Task Fingerprint_FindsRidgeEndingsAndBifurcations_InsideTheFinger()
    {
        Graph graph = await Load("fingerprint", "fingerprint.vnproj");

        using EvaluationCache cache = GraphEvaluator.Evaluate(graph);

        AssertAllSucceeded(graph, cache);
        // Two counters: ridge endings (40 when written) and bifurcations (24). Hundreds would mean the edge of the
        // finger or noise is counted; none would mean a broken skeleton.
        List<double> counts = graph.Nodes.OfType<MeasureObjectsNode>()
            .Select(node => cache.GetNumber(node.Id, MeasureObjectsNode.CountPort) ?? 0).ToList();
        Assert.Equal(2, counts.Count);
        Assert.All(counts, count => Assert.InRange(count, 10, 60));
    }

    // ---- galaxies: a Python node (scikit-image blob_log) ----

    [Fact]
    public async Task Galaxies_Loads_AndItsPythonCodeIsNotApprovedByTheProjectItself()
    {
        Graph graph = await Load("galaxies", "galaxies.vnproj");

        PythonNode python = graph.Nodes.OfType<PythonNode>().Single();
        Assert.Equal("Find galaxies", python.Title);
        // The security rule: code that comes with a project runs only after the user has reviewed and approved it.
        Assert.False(PythonNode.IsApproved(python.Code, runtime: null));
    }

    // ---- fire: D-Fire pictures and boxes -> YOLO data set -> trained detector / classifier ----

    /// <summary>The pictures are not in the repository (prepare_data.py makes them): only the project is checked.</summary>
    [Fact]
    public async Task Fire_Loads_WithoutWarnings_AndIsWiredAsItsReadmeSays()
    {
        string folder = Path.Combine(Examples, "fire");
        Graph graph = await Load("fire", "fire.vnproj");

        ImageFolderNode pictures = graph.Nodes.OfType<ImageFolderNode>().Single();
        Assert.Equal(Path.Combine(folder, "data", "train", "images"), pictures.Folder);
        List<GroundTruthNode> truths = graph.Nodes.OfType<GroundTruthNode>().ToList();
        Assert.Equal(["{name}_all.png", "{name}_fire.png", "{name}_smoke.png"], truths.Select(t => t.FileName).Order());
        Assert.All(truths, t => Assert.Equal(Path.Combine(folder, "data", "train", "truth"), t.Folder));

        DatasetNode dataset = graph.Nodes.OfType<DatasetNode>().Single();
        Assert.Equal(["fire", "smoke"], dataset.Classes);
        Assert.Equal(Path.Combine(folder, "dataset"), dataset.Folder);
        // Each class input is fed by the Ground truth of its own boxes.
        foreach ((string className, int index) in new[] { ("fire", 0), ("smoke", 1) })
        {
            Connection wire = graph.Connections.Single(c => c.TargetNodeId == dataset.Id && c.TargetPortId == DatasetNode.ObjectsPortOf(index));
            Assert.Equal($"{{name}}_{className}.png", truths.Single(t => t.Id == wire.SourceNodeId).FileName);
        }
        // The YOLO nodes start empty: Use in graph (training window) fills them.
        Assert.Null(graph.Nodes.OfType<YoloDetectorNode>().Single().ModelPath);
        Assert.Null(graph.Nodes.OfType<YoloClassifierNode>().Single().ModelPath);
        Assert.Null(graph.Nodes.OfType<OutputNode>().Single().Folder); // the first batch run writes only the data set
    }

    [ScikitImageFact]
    public async Task Galaxies_FindsTheObjectsOfTheDeepField()
    {
        Graph graph = await Load("galaxies", "galaxies.vnproj");
        PythonNode python = graph.Nodes.OfType<PythonNode>().Single();
        PythonNodeTestRuntime.Install().Trust.Trust(python.Code); // as if the user had approved it

        using EvaluationCache cache = GraphEvaluator.Evaluate(graph);

        AssertAllSucceeded(graph, cache);
        Assert.Null(cache.GetOutcome(python.Id)!.Message); // nothing printed: no deprecation warning of scikit-image
        Assert.InRange(cache.GetNumber(python.Id, python.Outputs.Single(p => p.Type == PortType.Number).Id) ?? 0, 450, 700);
    }

    // ---- helpers ----

    private static async Task<Graph> Load(string example, string file)
    {
        string folder = Path.Combine(Examples, example);
        GraphDocument document = await GraphDocumentFile.LoadAsync(Path.Combine(folder, file));
        GraphLoadResult loaded = GraphSerializer.FromDocument(document, NodeRegistry.CreateDefault(), folder);
        Assert.Empty(loaded.Warnings);
        return loaded.Graph;
    }

    private static void AssertAllSucceeded(Graph graph, EvaluationCache cache) =>
        // Reroute points are only a bend in a wire: the evaluator passes their input on and gives them no outcome.
        Assert.All(graph.Nodes.Where(node => node is not RerouteNode), node =>
            Assert.True(cache.GetOutcome(node.Id)?.Status == NodeStatus.Succeeded,
                $"{node.GetType().Name}: {cache.GetOutcome(node.Id)?.Message}"));

    /// <summary>The folder with VisionNodes.slnx, found upwards from the test binaries.</summary>
    private static string RepositoryRoot()
    {
        for (DirectoryInfo? folder = new(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "VisionNodes.slnx")))
            {
                return folder.FullName;
            }
        }
        throw new InvalidOperationException("The repository root (VisionNodes.slnx) was not found above " + AppContext.BaseDirectory);
    }
}
