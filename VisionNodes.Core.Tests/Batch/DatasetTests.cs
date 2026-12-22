using System.Text.Json.Nodes;
using OpenCvSharp;
using VisionNodes.Core.Algorithms;
using VisionNodes.Core.Batch;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Export.Python;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.Conversion;
using VisionNodes.Core.Nodes.IO;
using VisionNodes.Core.Nodes.Segmentation;
using VisionNodes.Core.Nodes.Thresholding;
using VisionNodes.Core.Registry;
using VisionNodes.Core.Tests.Export;

namespace VisionNodes.Core.Tests.Batch;

/// <summary>The Dataset node: the train / val split, the YOLO and COCO files, and runs into an existing data set.</summary>
public sealed class DatasetTests : IDisposable
{
    private const int ImageCount = 10;
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "visionnodes-dataset", Guid.NewGuid().ToString("N"));
    private readonly string _images;
    private string DatasetFolder => Path.Combine(_folder, "dataset");

    public DatasetTests()
    {
        _images = Path.Combine(_folder, "in");
        Directory.CreateDirectory(_images);
        // Every image: two bright squares on a dark background; image i has them i pixels further right.
        for (int i = 0; i < ImageCount; i++)
        {
            using var image = new Mat(40, 60, MatType.CV_8UC3, new Scalar(20, 20, 20));
            Cv2.Rectangle(image, new Rect(2 + i, 4, 10, 8), Scalar.All(230), -1);
            Cv2.Rectangle(image, new Rect(30 + i, 20, 6, 12), Scalar.All(230), -1);
            Cv2.ImWrite(Path.Combine(_images, $"img{i:00}.png"), image);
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

    /// <summary>Image folder -> gray -> Otsu -> connected components -> Dataset (+ the mask into Output).</summary>
    private Graph Pipeline(Action<DatasetNode> settings)
    {
        var graph = new Graph();
        var folder = graph.AddNode(new ImageFolderNode { Folder = _images });
        var gray = graph.AddNode(new GrayscaleNode());
        var otsu = graph.AddNode(new OtsuThresholdNode());
        var components = graph.AddNode(new ConnectedComponentsNode());
        var dataset = graph.AddNode(new DatasetNode { Folder = DatasetFolder, ClassName = "fire" });
        settings(dataset);
        var output = graph.AddNode(new OutputNode { Folder = Path.Combine(_folder, "out") });
        Assert.True(graph.Connect(folder.Id, ImageFolderNode.OutputPort, gray.Id, GrayscaleNode.InputPort).IsSuccess);
        Assert.True(graph.Connect(gray.Id, GrayscaleNode.OutputPort, otsu.Id, ThresholdNodeBase.InputPort).IsSuccess);
        Assert.True(graph.Connect(otsu.Id, ThresholdNodeBase.MaskPort, components.Id, ConnectedComponentsNode.InputPort).IsSuccess);
        Assert.True(graph.Connect(folder.Id, ImageFolderNode.OutputPort, dataset.Id, DatasetNode.ImagePort).IsSuccess);
        Assert.True(graph.Connect(components.Id, ConnectedComponentsNode.LabelsPort, dataset.Id, DatasetNode.ObjectsPort).IsSuccess);
        Assert.True(graph.Connect(otsu.Id, ThresholdNodeBase.MaskPort, output.Id, OutputNode.InputPort).IsSuccess);
        return graph;
    }

    private static async Task<BatchSummary> Run(Graph graph)
    {
        BatchPlan? plan = BatchPlan.TryCreate(graph.CreateSnapshot(), out string? error);
        Assert.True(plan is not null, error);
        BatchSummary summary = await BatchRunner.RunAsync(plan, new BatchOptions { MaxParallelism = 3 });
        Assert.Empty(summary.Failures);
        return summary;
    }

    private string[] Files(params string[] parts) =>
        Directory.GetFiles(Path.Combine([DatasetFolder, .. parts])).Select(Path.GetFileName).Order().ToArray()!;

    [Fact]
    public void Split_IsExact_Reproducible_AndKeepsGroupsTogether()
    {
        IReadOnlyList<bool> split = BatchPlan.PlanSplit(30, 20, 1, seed: 7);
        Assert.Equal(6, split.Count(v => v));
        Assert.Equal(split, BatchPlan.PlanSplit(30, 20, 1, seed: 7));
        Assert.NotEqual(split, BatchPlan.PlanSplit(30, 20, 1, seed: 8));

        // Groups of 5 consecutive items: 6 groups, 20 % -> 1 group = 5 items, all neighbours.
        IReadOnlyList<bool> grouped = BatchPlan.PlanSplit(30, 20, 5, seed: 3);
        Assert.Equal(5, grouped.Count(v => v));
        for (int group = 0; group < 6; group++)
        {
            Assert.Single(grouped.Skip(group * 5).Take(5).Distinct());
        }

        // Never an empty side: a small share still gives one val group, a large one leaves one train group.
        Assert.Equal(1, BatchPlan.PlanSplit(3, 5, 1, 1).Count(v => v));
        Assert.Equal(1, BatchPlan.PlanSplit(2, 90, 1, 1).Count(v => !v));
        Assert.All(BatchPlan.PlanSplit(1, 50, 1, 1), v => Assert.False(v));
        Assert.All(BatchPlan.PlanSplit(10, 0, 1, 1), v => Assert.False(v));
    }

    [Fact]
    public void Polygons_FollowTheOutline_InImageCoordinates()
    {
        using var labels = new Mat(40, 60, MatType.CV_32SC1, Scalar.All(0));
        labels[new Rect(10, 5, 20, 10)].SetTo(Scalar.All(3));
        labels.Set(30, 50, 4); // a single pixel: no area as a polygon -> its box

        IReadOnlyList<AnnotatedObject> objects = Annotations.Extract(labels, polygons: true);

        Assert.Equal(2, objects.Count);
        Point[] rectangle = objects[0].Polygons[0];
        Assert.Equal(4, rectangle.Length); // the staircase-free outline of a rectangle: its 4 corners
        Assert.Contains(new Point(10, 5), rectangle);
        Assert.Contains(new Point(29, 14), rectangle);
        Assert.Equal(4, objects[1].Polygons[0].Length);
        Assert.Equal(200, objects[0].Area);
    }

    [Fact]
    public async Task Yolo_WritesImagesLabelsAndDataYaml_IntoTheSplits()
    {
        await Run(Pipeline(d => { d.ValidationPercent = 30; d.Seed = 5; }));

        string[] train = Files("images", "train"), val = Files("images", "val");
        Assert.Equal(7, train.Length);
        Assert.Equal(3, val.Length);
        Assert.All(train.Concat(val), name => Assert.EndsWith(".jpg", name));
        Assert.Equal(train.Select(Path.GetFileNameWithoutExtension), Files("labels", "train").Select(Path.GetFileNameWithoutExtension));

        // img00: squares (2, 4) 10 x 8 and (30, 20) 6 x 12 in 60 x 40 -> class 0, center and size relative to the image.
        string split = train.Contains("img00.jpg") ? "train" : "val";
        string[] lines = File.ReadAllLines(Path.Combine(DatasetFolder, "labels", split, "img00.txt"));
        Assert.Equal(["0 0.116667 0.2 0.166667 0.2", "0 0.55 0.65 0.1 0.3"], lines);

        string yaml = File.ReadAllText(Path.Combine(DatasetFolder, "data.yaml"));
        Assert.Contains("train: images/train", yaml);
        Assert.Contains("  0: 'fire'", yaml);
        Assert.DoesNotContain("path:", yaml);
    }

    [Fact]
    public async Task Corrections_AreWritten_AndALeftOutImageIsNot()
    {
        // img00: its first square (2, 4) 10 x 8 removed, a box drawn; img01 left out of the data set.
        AnnotationCorrections corrections = AnnotationCorrections.None
            .With(new ItemCorrection("img00", [new ObjectEdit(0, new AnnotationBox(2, 4, 10, 8), Removed: true)],
                [new AddedObject(0, new AnnotationBox(40, 2, 12, 6))]))
            .With(new ItemCorrection("img01", [], [], Excluded: true));

        await Run(Pipeline(d => d.Corrections = corrections.ToJson()));

        string[] images = [.. Files("images", "train"), .. Files("images", "val")];
        Assert.Equal(ImageCount - 1, images.Length);
        Assert.DoesNotContain("img01.jpg", images);
        string split = Files("images", "train").Contains("img00.jpg") ? "train" : "val";
        // The found square that stays, then the drawn box: center (46, 5), 12 x 6 in 60 x 40.
        Assert.Equal(["0 0.55 0.65 0.1 0.3", "0 0.766667 0.125 0.2 0.15"],
            File.ReadAllLines(Path.Combine(DatasetFolder, "labels", split, "img00.txt")));
    }

    [Fact]
    public void PythonExport_CarriesTheCorrections_AsData()
    {
        string corrections = AnnotationCorrections.None
            .With(new ItemCorrection("img00", [new ObjectEdit(0, new AnnotationBox(2, 4, 10, 8), Removed: true)], [new AddedObject(1, new AnnotationBox(-3, 0, 5, 5))]))
            .With(new ItemCorrection("img01", [], [], Excluded: true))
            .With(new ItemCorrection("img02", [], [], Reviewed: true)) // only the window's bookkeeping: not in the script
            .ToJson();
        Graph graph = TwoClasses(d => d.Corrections = corrections);

        PythonExportResult result = PythonExporter.Export(graph, graph, [], NodeRegistry.CreateDefault());

        Assert.Contains("\"img00\": {\"excluded\": False, \"edits\": [(0, (2, 4, 10, 8), True, None, None)], \"added\": [(1, (-3, 0, 5, 5))]},", result.Code);
        Assert.Contains("\"img01\": {\"excluded\": True, \"edits\": [], \"added\": []},", result.Code);
        Assert.DoesNotContain("\"img02\"", result.Code);
        Assert.Contains("corrections=corrections", result.Code);
        Assert.DoesNotContain(result.Notes, n => n.Message.Contains("corrections", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Every kind of correction at once - what the review window can do - on two classes (the same squares in both).
    /// Image i has square A at (2 + i, 4) 10 x 8 and square B at (30 + i, 20) 6 x 12.
    /// </summary>
    private static string EveryKindOfCorrection() => AnnotationCorrections.None
        .With(new ItemCorrection("img00",
            [
                new ObjectEdit(0, new AnnotationBox(2, 4, 10, 8), Removed: true),                   // A of class 0 removed
                new ObjectEdit(1, new AnnotationBox(30, 20, 6, 12), NewClass: 0),                   // B of class 1 -> class 0, same pixels
                new ObjectEdit(0, new AnnotationBox(30, 20, 6, 12), NewBox: new AnnotationBox(28, 18, 10, 16)), // B of class 0 resized
                new ObjectEdit(0, new AnnotationBox(50, 30, 5, 5), Removed: true)                   // matches nothing
            ],
            [
                new AddedObject(1, new AnnotationBox(0, 0, 20, 20)), // over A of class 1: an extra layer
                new AddedObject(1, new AnnotationBox(5, 5, 4, 4))    // over that one too: a second extra layer
            ]))
        .With(new ItemCorrection("img01", [], [], Excluded: true))
        // A box a little off (IoU 0.65 with A at (5, 4)) still finds the object.
        .With(new ItemCorrection("IMG03", [new ObjectEdit(0, new AnnotationBox(6, 5, 10, 8), NewClass: 1)], []))
        .ToJson();

    [PythonFact]
    public async Task ExportedScript_AppliesTheCorrections_LikeTheApp_Yolo_Polygons_WithCopies()
    {
        string pythonSet = await RunAppAndScript(TwoClasses(d =>
        {
            d.Shapes = AnnotationShape.Polygons;
            d.ImageFormat = OutputFormat.Png;
            d.AugmentCopies = 1;
            d.ValidationPercent = 30;
            d.Seed = 2;
            d.Corrections = EveryKindOfCorrection();
        }));

        AssertSameDataSet(pythonSet);
        // The corrections really changed something: img01 is gone, img00 has 5 objects (class 1's A, B as class 0, the
        // resized B, the two drawn boxes) instead of 4.
        Assert.DoesNotContain(Directory.GetFiles(DatasetFolder, "img01*", SearchOption.AllDirectories), _ => true);
        string split = File.Exists(Path.Combine(DatasetFolder, "labels", "train", "img00.txt")) ? "train" : "val";
        Assert.Equal(5, File.ReadAllLines(Path.Combine(DatasetFolder, "labels", split, "img00.txt")).Length);
    }

    [PythonFact]
    public async Task ExportedScript_AppliesTheCorrections_LikeTheApp_Classification()
    {
        AddEmptyImages(2);
        string pythonSet = await RunAppAndScript(TwoClasses(d =>
        {
            d.Format = DatasetFormat.Classification;
            d.ImageFormat = OutputFormat.Png;
            d.ValidationPercent = 30;
            d.Seed = 4;
            d.Corrections = EveryKindOfCorrection();
        }));

        AssertSameDataSet(pythonSet);
        Assert.DoesNotContain(Directory.GetFiles(DatasetFolder, "img01*", SearchOption.AllDirectories), _ => true);
    }

    [Theory]
    [InlineData(true, PythonNoteKind.Info, "the command line writes the data set")]
    [InlineData(false, PythonNoteKind.Warning, "this script only counts the objects")]
    public void PythonExport_SaysWhetherTheScriptWritesTheDataSet(bool commandLine, PythonNoteKind kind, string message)
    {
        Graph graph = Pipeline(_ => { });

        PythonExportResult result = PythonExporter.Export(graph, graph, [], NodeRegistry.CreateDefault(),
            new PythonExportOptions { IncludeCommandLine = commandLine });

        // Only the command line writes it: without it, pipeline() alone just counts.
        PythonExportNote note = Assert.Single(result.Notes, n => n.Message.StartsWith("Dataset:"));
        Assert.Equal(kind, note.Kind);
        Assert.Contains(message, note.Message);
    }

    [Fact]
    public void Review_ComputesAnItem_AsTheBatchWould_WithoutTouchingTheGraph()
    {
        Graph graph = Pipeline(_ => { });
        DatasetReview? review = DatasetReview.TryCreate(graph.CreateSnapshot(), out string? error);
        Assert.True(review is not null, error);
        Assert.Equal(ImageCount, review.Items.Count);

        using ReviewItem item = review.Evaluate(3, CancellationToken.None);

        Assert.Equal("img03", item.Stem);
        Assert.Equal(new Size(60, 40), item.Image.Size());
        Assert.Equal([new Rect(5, 4, 10, 8), new Rect(33, 20, 6, 12)], item.Found.Select(o => o.Object.Box));
        Assert.Equal(1, graph.Nodes.OfType<ImageFolderNode>().Single().PreviewIndex); // the editor's preview stays
    }

    [Fact]
    public async Task Coco_WritesOneJsonPerSplit_WithBoxesAndPolygons()
    {
        await Run(Pipeline(d => { d.Format = DatasetFormat.Coco; d.Shapes = AnnotationShape.Polygons; d.ImageFormat = OutputFormat.Png; }));

        JsonObject train = Coco("train"), val = Coco("val");
        Assert.Equal(8, train["images"]!.AsArray().Count);
        Assert.Equal(2, val["images"]!.AsArray().Count);
        Assert.Equal(16, train["annotations"]!.AsArray().Count);
        Assert.Equal("fire", train["categories"]![0]!["name"]!.GetValue<string>());

        // img00: the first square is at (2, 4), 10 x 8.
        JsonNode? image = train["images"]!.AsArray().Concat(val["images"]!.AsArray())
            .First(i => i!["file_name"]!.GetValue<string>() == "img00.png");
        JsonObject coco = train["images"]!.AsArray().Contains(image) ? train : val;
        long id = image!["id"]!.GetValue<long>();
        JsonNode first = coco["annotations"]!.AsArray().First(a => a!["image_id"]!.GetValue<long>() == id)!;
        Assert.Equal([2, 4, 10, 8], first["bbox"]!.AsArray().Select(v => v!.GetValue<int>()));
        Assert.Equal(80, first["area"]!.GetValue<int>());
        Assert.Equal(8, first["segmentation"]![0]!.AsArray().Count); // 4 corners, x and y
    }

    private JsonObject Coco(string split) =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(DatasetFolder, "annotations", $"instances_{split}.json")))!.AsObject();

    [Fact]
    public async Task ARunWithAnotherSplit_MovesItems_WithoutDuplicates()
    {
        await Run(Pipeline(d => { d.Format = DatasetFormat.Coco; d.Seed = 1; }));
        await Run(Pipeline(d => { d.Format = DatasetFormat.Coco; d.Seed = 2; d.ValidationPercent = 50; }));

        string[] train = Files("images", "train"), val = Files("images", "val");
        Assert.Equal(5, val.Length);
        Assert.Equal(ImageCount, train.Concat(val).Distinct().Count());
        Assert.Empty(train.Intersect(val));
        // The JSON files say the same as the folders - nothing left over from the first run.
        Assert.Equal(train, Coco("train")["images"]!.AsArray().Select(i => i!["file_name"]!.GetValue<string>()).Order());
        Assert.Equal(val, Coco("val")["images"]!.AsArray().Select(i => i!["file_name"]!.GetValue<string>()).Order());
        Assert.Equal(2 * val.Length, Coco("val")["annotations"]!.AsArray().Count);
    }

    /// <summary>
    /// The folder of an existing data set as the source, and the same data set as the target: the run would delete the
    /// originals (another format or split counts as "left by an earlier run") - it must not start.
    /// </summary>
    [Theory]
    [InlineData(DatasetFormat.Yolo, "images/train")]
    [InlineData(DatasetFormat.Yolo, "images/val")]
    [InlineData(DatasetFormat.Coco, "images/train")]
    [InlineData(DatasetFormat.Classification, "train/fire")]
    [InlineData(DatasetFormat.Classification, "val/smoke")] // not one of the run's classes: cleaned all the same
    public void SourceImagesInsideTheDataSet_AreRefused(DatasetFormat format, string folder)
    {
        string inside = Path.Combine([DatasetFolder, .. folder.Split('/')]);
        Directory.CreateDirectory(Path.GetDirectoryName(inside)!);
        Directory.Move(_images, inside);
        Graph graph = Pipeline(d => d.Format = format); // images as .jpg, the sources are .png
        graph.Nodes.OfType<ImageFolderNode>().Single().Folder = inside;

        Assert.Null(BatchPlan.TryCreate(graph.CreateSnapshot(), out string? error));
        Assert.Contains("source images are inside the data set", error);
    }

    [Fact]
    public async Task SourceImagesInAnotherFolderOfTheDataSet_AreKept()
    {
        string raw = Path.Combine(DatasetFolder, "images", "raw");
        Directory.CreateDirectory(Path.GetDirectoryName(raw)!);
        Directory.Move(_images, raw);
        Graph graph = Pipeline(_ => { });
        graph.Nodes.OfType<ImageFolderNode>().Single().Folder = raw;

        await Run(graph);

        Assert.Equal(ImageCount, Directory.GetFiles(raw, "*.png").Length);
        Assert.Equal(ImageCount, Files("images", "train").Length + Files("images", "val").Length);
    }

    [PythonFact]
    public void ExportedScript_RefusesSourceImagesInsideTheDataSet()
    {
        Graph graph = Pipeline(_ => { });
        string script = Path.Combine(_folder, "pipeline.py");
        File.WriteAllText(script, PythonExporter.Export(graph, graph, [], NodeRegistry.CreateDefault()).Code);
        string inside = Path.Combine(DatasetFolder, "images", "train");
        Directory.CreateDirectory(Path.GetDirectoryName(inside)!);
        Directory.Move(_images, inside);

        (int exit, string printed) = PythonEnvironment.Run(PythonEnvironment.Executable!,
            [script, inside, "--dataset", DatasetFolder, "-o", Path.Combine(_folder, "python-out")], TimeSpan.FromMinutes(1));

        Assert.NotEqual(0, exit);
        Assert.Contains("source images are inside the data set", printed);
        Assert.Equal(ImageCount, Directory.GetFiles(inside, "*.png").Length);
    }

    [Fact]
    public async Task ASecondSource_IsAddedToTheDataSet()
    {
        await Run(Pipeline(d => d.Format = DatasetFormat.Coco));
        // Another "video": the same images under other names, into the same data set.
        foreach (string file in Directory.GetFiles(_images))
        {
            File.Move(file, Path.Combine(_images, "b_" + Path.GetFileName(file)));
        }
        await Run(Pipeline(d => d.Format = DatasetFormat.Coco));

        Assert.Equal(2 * ImageCount, Files("images", "train").Length + Files("images", "val").Length);
        JsonArray images = Coco("train")["images"]!.AsArray();
        Assert.Equal(images.Count, images.Select(i => i!["id"]!.GetValue<long>()).Distinct().Count()); // ids stay unique
    }

    [Fact]
    public async Task Augmentation_AddsCopiesOfTrainingImagesOnly()
    {
        await Run(Pipeline(d => { d.AugmentCopies = 2; d.ImageFormat = OutputFormat.Png; }));

        string[] train = Files("images", "train"), val = Files("images", "val");
        Assert.Equal(8 * 3, train.Length); // 8 training images, each with 2 copies
        Assert.Equal(2, val.Length);
        Assert.DoesNotContain(val, name => name.Contains("_aug"));
        Assert.Equal(train.Select(Path.GetFileNameWithoutExtension), Files("labels", "train").Select(Path.GetFileNameWithoutExtension));
        // Every copy belongs to a training image of the run.
        Assert.All(train.Where(n => n.Contains("_aug")), copy =>
            Assert.Contains(copy[..copy.IndexOf("_aug", StringComparison.Ordinal)] + ".png", train));
    }

    [Fact]
    public async Task ARunWithOtherSettings_LeavesNoOldCopies()
    {
        await Run(Pipeline(d => { d.AugmentCopies = 3; d.Seed = 1; }));
        // Fewer copies and another split: an image now in val must not keep its copies in train.
        await Run(Pipeline(d => { d.AugmentCopies = 1; d.Seed = 2; d.ValidationPercent = 50; }));

        string[] train = Files("images", "train"), val = Files("images", "val");
        Assert.Equal(5 * 2, train.Length);
        Assert.Equal(5, val.Length);
        var trainStems = train.Where(n => !n.Contains("_aug")).Select(Path.GetFileNameWithoutExtension).ToHashSet();
        Assert.All(train.Where(n => n.Contains("_aug")), copy =>
        {
            Assert.EndsWith("_aug1.jpg", copy);
            Assert.Contains(copy[..copy.IndexOf("_aug", StringComparison.Ordinal)], trainStems);
        });
        Assert.Equal(train.Length, Files("labels", "train").Length);
    }

    [Fact]
    public async Task Augmentation_InCoco_IsMergedLikeTheOriginals()
    {
        await Run(Pipeline(d => { d.Format = DatasetFormat.Coco; d.AugmentCopies = 2; }));
        await Run(Pipeline(d => { d.Format = DatasetFormat.Coco; d.AugmentCopies = 1; }));

        JsonArray images = Coco("train")["images"]!.AsArray();
        Assert.Equal(8 * 2, images.Count); // the second run's copies replaced the first run's
        Assert.Equal(Files("images", "train"), images.Select(i => i!["file_name"]!.GetValue<string>()).Order());
        Assert.DoesNotContain(Coco("val")["images"]!.AsArray(), i => i!["file_name"]!.GetValue<string>().Contains("_aug"));
    }

    [Fact]
    public void Plan_RefusesAnImageNamedLikeACopy()
    {
        File.Copy(Path.Combine(_images, "img00.png"), Path.Combine(_images, "img00_aug1.png"));
        Assert.Contains("augmented copy of 'img00'", PlanError(Pipeline(d => d.AugmentCopies = 1)));
    }

    /// <summary>The same objects fed to the second class too: every object is annotated once per class.</summary>
    private Graph TwoClasses(Action<DatasetNode> settings)
    {
        Graph graph = Pipeline(d => { d.ClassName = "fire, smoke"; settings(d); });
        var components = graph.Nodes.OfType<ConnectedComponentsNode>().Single();
        var dataset = graph.Nodes.OfType<DatasetNode>().Single();
        Assert.True(graph.Connect(components.Id, ConnectedComponentsNode.LabelsPort, dataset.Id, DatasetNode.ObjectsPortOf(1)).IsSuccess);
        return graph;
    }

    [Fact]
    public async Task TwoClasses_InYolo_ClassNumbersAndNames()
    {
        await Run(TwoClasses(_ => { }));

        string split = Files("images", "train").Contains("img00.jpg") ? "train" : "val";
        string[] lines = File.ReadAllLines(Path.Combine(DatasetFolder, "labels", split, "img00.txt"));
        Assert.Equal(["0 0.116667 0.2 0.166667 0.2", "0 0.55 0.65 0.1 0.3", "1 0.116667 0.2 0.166667 0.2", "1 0.55 0.65 0.1 0.3"], lines);
        string yaml = File.ReadAllText(Path.Combine(DatasetFolder, "data.yaml"));
        Assert.Contains("  0: 'fire'\n  1: 'smoke'\n", yaml);
    }

    [Fact]
    public async Task TwoClasses_InCoco_OneCategoryEach()
    {
        await Run(TwoClasses(d => d.Format = DatasetFormat.Coco));

        JsonObject train = Coco("train");
        Assert.Equal(["fire", "smoke"], train["categories"]!.AsArray().Select(c => c!["name"]!.GetValue<string>()));
        Assert.Equal([1, 2], train["annotations"]!.AsArray().Select(a => a!["category_id"]!.GetValue<int>()).Distinct().Order());
    }

    [Fact]
    public async Task WithoutAnOutputFolder_OnlyTheDataSetIsWritten()
    {
        Graph graph = Pipeline(_ => { });
        graph.Nodes.OfType<OutputNode>().Single().Folder = null;

        BatchPlan plan = BatchPlan.TryCreate(graph.CreateSnapshot(), out string? error)!;
        Assert.Null(error);
        Assert.False(plan.SavesResults);
        await BatchRunner.RunAsync(plan);

        Assert.False(Directory.Exists(Path.Combine(_folder, "out")));
        Assert.Equal(ImageCount, Files("images", "train").Length + Files("images", "val").Length);
        Assert.True(File.Exists(Path.Combine(DatasetFolder, BatchPlan.CsvFileName))); // the CSV goes with the data set
        Assert.DoesNotContain(Files(), name => name.EndsWith(".png", StringComparison.Ordinal)); // no result images
    }

    // ---- classification: one folder per class ----

    /// <summary>Black pictures: nothing above any threshold - no objects, so the background class.</summary>
    private void AddEmptyImages(int count)
    {
        for (int i = 0; i < count; i++)
        {
            using var image = new Mat(40, 60, MatType.CV_8UC3, Scalar.All(0));
            Cv2.ImWrite(Path.Combine(_images, $"empty{i:00}.png"), image);
        }
    }

    /// <summary>Every file below the data set folder: "train/fire/img00.jpg" (the CSV left out).</summary>
    private string[] AllFiles() => Directory.GetFiles(DatasetFolder, "*", SearchOption.AllDirectories)
        .Select(f => Path.GetRelativePath(DatasetFolder, f).Replace('\\', '/'))
        .Where(f => f != BatchPlan.CsvFileName).Order(StringComparer.Ordinal).ToArray();

    [Fact]
    public async Task Classification_SortsTheImagesIntoClassFolders()
    {
        AddEmptyImages(4);

        await Run(Pipeline(d => { d.Format = DatasetFormat.Classification; d.BackgroundClass = "no_fire"; d.ValidationPercent = 30; }));

        string[] files = AllFiles();
        Assert.Equal(ImageCount + 4, files.Length);
        Assert.All(files, f => Assert.Matches(@"^(train|val)/(fire|no_fire)/[a-z]+\d\d\.jpg$", f));
        Assert.Equal(ImageCount, files.Count(f => f.Contains("/fire/img")));
        Assert.Equal(4, files.Count(f => f.Contains("/no_fire/empty")));
        Assert.Equal(4, files.Count(f => f.StartsWith("val/", StringComparison.Ordinal))); // 30 % of 14
        Assert.False(File.Exists(Path.Combine(DatasetFolder, "data.yaml"))); // the folder names are the classes
    }

    [Fact]
    public async Task Classification_WithoutBackground_LeavesEmptyImagesOut()
    {
        AddEmptyImages(3);

        await Run(Pipeline(d => { d.Format = DatasetFormat.Classification; d.BackgroundClass = ""; }));

        Assert.Equal(ImageCount, AllFiles().Length);
        Assert.DoesNotContain(AllFiles(), f => f.Contains("empty"));
    }

    [Fact]
    public void Classification_TheClassCoveringTheMostPixels_Wins()
    {
        AnnotatedObject Box(int area) => new(new Rect(0, 0, area, 1), area, []);
        string[] classes = ["fire", "smoke"];

        Assert.Equal("smoke", DatasetNode.ImageClass([new(0, Box(10)), new(1, Box(8)), new(1, Box(4))], classes, "background"));
        Assert.Equal("fire", DatasetNode.ImageClass([new(0, Box(6)), new(1, Box(6))], classes, "background")); // tie: the lower number
        Assert.Equal("background", DatasetNode.ImageClass([], classes, "background"));
        Assert.Null(DatasetNode.ImageClass([], classes, null));
    }

    [Fact]
    public async Task Classification_ARunWithAnotherClass_MovesTheImagesAndTheirCopies()
    {
        await Run(Pipeline(d => { d.Format = DatasetFormat.Classification; d.AugmentCopies = 2; }));
        Assert.Contains(AllFiles(), f => f.StartsWith("train/fire/", StringComparison.Ordinal) && f.Contains("_aug2"));

        // The same pictures now say "smoke", without copies: nothing may stay under fire.
        await Run(Pipeline(d => { d.Format = DatasetFormat.Classification; d.ClassName = "smoke"; d.Seed = 2; }));

        string[] files = AllFiles();
        Assert.Equal(ImageCount, files.Length);
        Assert.All(files, f => Assert.Contains("/smoke/", f));
        Assert.DoesNotContain(files, f => f.Contains("_aug"));
    }

    [Fact]
    public void Classification_Plan_RefusesBadFolderNames()
    {
        Assert.Contains("background class 'Fire' is also one of the classes", PlanError(Pipeline(d => { d.Format = DatasetFormat.Classification; d.BackgroundClass = "Fire"; })));
        Assert.Contains("cannot be a folder name", PlanError(Pipeline(d => { d.Format = DatasetFormat.Classification; d.ClassName = "fire:red"; })));
        Assert.Contains("cannot be a folder name", PlanError(Pipeline(d => { d.Format = DatasetFormat.Classification; d.BackgroundClass = ".."; })));
    }

    [Fact]
    public void Classification_Preview_SaysTheClass()
    {
        Graph graph = Pipeline(d => { d.Format = DatasetFormat.Classification; });
        Graph plain = Pipeline(_ => { });
        using EvaluationCache withCaption = GraphEvaluator.Evaluate(graph);
        using EvaluationCache without = GraphEvaluator.Evaluate(plain);
        Mat a = withCaption.GetImage(graph.Nodes.OfType<DatasetNode>().Single().Id, DatasetNode.PreviewPort)!;
        Mat b = without.GetImage(plain.Nodes.OfType<DatasetNode>().Single().Id, DatasetNode.PreviewPort)!;

        using Mat difference = new Mat();
        Cv2.Absdiff(a, b, difference);
        Assert.True(Cv2.CountNonZero(difference.Reshape(1)) > 0); // "Class: fire" in the corner
    }

    // ---- the exported Python script writes the same data set ----

    /// <summary>The app's batch run into the data set folder, the exported script (command line) into another one.</summary>
    private async Task<string> RunAppAndScript(Graph graph, bool withOutputFolder = true)
    {
        await Run(graph);
        string script = Path.Combine(_folder, "pipeline.py");
        File.WriteAllText(script, PythonExporter.Export(graph, graph, [], NodeRegistry.CreateDefault()).Code);
        string pythonSet = Path.Combine(_folder, "python-dataset");
        List<string> arguments = [script, _images, "--dataset", pythonSet];
        if (withOutputFolder)
        {
            arguments.AddRange(["-o", Path.Combine(_folder, "python-out")]);
        }
        (int exit, string printed) = PythonEnvironment.Run(PythonEnvironment.Executable!, arguments, TimeSpan.FromMinutes(2));
        Assert.True(exit == 0, printed);
        return pythonSet;
    }

    /// <summary>Same files; same text of every .txt / .yaml; same JSON; same pixels of every image.</summary>
    private void AssertSameDataSet(string pythonSet)
    {
        string[] Relative(string root) => Directory.GetFiles(root, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/')).Order(StringComparer.Ordinal).ToArray();
        string[] files = Relative(DatasetFolder);
        Assert.Equal(files.Where(f => f != BatchPlan.CsvFileName), Relative(pythonSet).Where(f => f != BatchPlan.CsvFileName));
        foreach (string file in files.Where(f => f != BatchPlan.CsvFileName))
        {
            string app = Path.Combine(DatasetFolder, file), python = Path.Combine(pythonSet, file);
            switch (Path.GetExtension(file))
            {
                case ".txt" or ".yaml":
                    Assert.Equal(File.ReadAllText(app), File.ReadAllText(python));
                    break;
                case ".json":
                    Assert.True(JsonNode.DeepEquals(JsonNode.Parse(File.ReadAllText(app)), JsonNode.Parse(File.ReadAllText(python))), file);
                    break;
                default:
                    using (Mat a = Cv2.ImRead(app, ImreadModes.Unchanged))
                    using (Mat b = Cv2.ImRead(python, ImreadModes.Unchanged))
                    {
                        Assert.True(Cv2.Norm(a, b, NormTypes.L1) == 0, $"{file}: the pixels differ");
                    }
                    break;
            }
        }
    }

    [PythonFact]
    public async Task ExportedScript_WritesTheSameDataSet_Yolo_TwoClasses_Polygons()
    {
        string pythonSet = await RunAppAndScript(TwoClasses(d =>
        {
            d.Shapes = AnnotationShape.Polygons;
            d.ImageFormat = OutputFormat.Png;
            d.ValidationPercent = 30;
            d.KeepTogether = 2;
            d.Seed = 5;
        }));
        AssertSameDataSet(pythonSet);
    }

    [PythonFact]
    public async Task ExportedScript_WritesTheSameDataSet_Coco_WithAugmentation()
    {
        // Augmentation is marked "may differ" in the export; with the same OpenCV version it is expected to match.
        string pythonSet = await RunAppAndScript(Pipeline(d =>
        {
            d.Format = DatasetFormat.Coco;
            d.ImageFormat = OutputFormat.Png;
            d.AugmentCopies = 2;
            d.AugmentHue = 10;
            d.Seed = 3;
        }));
        AssertSameDataSet(pythonSet);
    }

    [PythonFact]
    public async Task ExportedScript_WritesTheSameDataSet_Classification_WithCopies()
    {
        AddEmptyImages(3);
        string pythonSet = await RunAppAndScript(TwoClasses(d =>
        {
            d.Format = DatasetFormat.Classification;
            d.ImageFormat = OutputFormat.Png;
            d.AugmentCopies = 1;
            d.ValidationPercent = 30;
            d.Seed = 4;
        }));
        AssertSameDataSet(pythonSet);
        Assert.Contains(Directory.GetDirectories(Path.Combine(pythonSet, "train")), d => Path.GetFileName(d) == "background");
    }

    [PythonFact]
    public async Task ExportedScript_WithoutAnOutputFolder_WritesOnlyTheDataSet()
    {
        Graph graph = Pipeline(d => d.ImageFormat = OutputFormat.Png);
        graph.Nodes.OfType<OutputNode>().Single().Folder = null;

        string pythonSet = await RunAppAndScript(graph, withOutputFolder: false);

        AssertSameDataSet(pythonSet);
        Assert.True(File.Exists(Path.Combine(pythonSet, BatchPlan.CsvFileName))); // the CSV goes with the data set
        Assert.False(Directory.Exists(Path.Combine(_folder, "python-out")));
    }

    [Fact]
    public void Export_MarksAugmentation_AsMayDiffer_AndOnlyThen()
    {
        PythonExportResult plain = PythonExporter.Export(Pipeline(_ => { }), Pipeline(_ => { }), [], NodeRegistry.CreateDefault());
        Graph augmented = Pipeline(d => d.AugmentCopies = 1);
        PythonExportResult withCopies = PythonExporter.Export(augmented, augmented, [], NodeRegistry.CreateDefault());

        Assert.Contains("dataset = _DatasetWriter(", plain.Code);
        Assert.DoesNotContain(plain.Notes, n => n.Kind == PythonNoteKind.MayDiffer);
        Assert.Contains(withCopies.Notes, n => n.Kind == PythonNoteKind.MayDiffer && n.Message.Contains("augmented"));
        Assert.NotEmpty(withCopies.MayDifferLines);
    }

    [Fact]
    public void Plan_ReportsMissingSettings()
    {
        Assert.Contains("listed twice", PlanError(Pipeline(d => d.ClassName = "fire, Fire")));
        Graph noObjects = Pipeline(_ => { });
        Assert.True(noObjects.Disconnect(noObjects.Connections.Single(c => c.TargetPortId == DatasetNode.ObjectsPort)));
        Assert.Contains("at least one class", PlanError(noObjects));
        Graph neither = Pipeline(_ => { });
        neither.Nodes.OfType<OutputNode>().Single().Folder = null;
        neither.Nodes.OfType<DatasetNode>().Single().Folder = null;
        Assert.Contains("Dataset node", PlanError(neither));

        Assert.Contains("Folder", PlanError(Pipeline(d => d.Folder = null)));
        Assert.Contains("Classes", PlanError(Pipeline(d => d.ClassName = " , ")));

        Graph two = Pipeline(_ => { });
        two.AddNode(new DatasetNode { Folder = DatasetFolder });
        Assert.Contains("2 Dataset nodes", PlanError(two));

        // A bypassed Dataset node is switched off: the run only writes the Output node's results.
        Graph off = Pipeline(_ => { });
        Assert.True(off.TrySetBypassed(off.Nodes.OfType<DatasetNode>().Single().Id, true, out _));
        Assert.Null(BatchPlan.TryCreate(off.CreateSnapshot(), out _)!.Dataset);
    }

    private static string PlanError(Graph graph)
    {
        Assert.Null(BatchPlan.TryCreate(graph.CreateSnapshot(), out string? error));
        return error!;
    }
}
