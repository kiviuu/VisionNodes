using System.Text.Json;
using OpenCvSharp;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.IO;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.Color;
using VisionNodes.Core.Nodes.Conversion;
using VisionNodes.Core.Nodes.Filters;
using VisionNodes.Core.Nodes.IO;
using VisionNodes.Core.Registry;
using VisionNodes.Core.Serialization;
using VisionNodes.Core.Tests.Registry;

namespace VisionNodes.Core.Tests.Serialization;

public sealed class GraphSerializerTests : IDisposable
{
    private readonly string _projectDirectory =
        Path.Combine(Path.GetTempPath(), "VisionNodes.Tests", Guid.NewGuid().ToString("N"));

    private readonly NodeRegistry _registry = NodeRegistry.CreateDefault();

    public void Dispose()
    {
        if (Directory.Exists(_projectDirectory))
        {
            Directory.Delete(_projectDirectory, recursive: true);
        }
    }

    /// <summary>Load -> Grayscale -> Blur with non-default parameters.</summary>
    private (Graph Graph, LoadImageNode Load, GaussianBlurNode Blur) BuildPipeline()
    {
        var graph = new Graph();
        var load = graph.AddNode(new LoadImageNode
        {
            FilePath = Path.Combine(_projectDirectory, "images", "cells.png")
        });
        var gray = graph.AddNode(new GrayscaleNode());
        var blur = graph.AddNode(new GaussianBlurNode { Sigma = 2.5, KernelRadius = 3 });
        graph.Connect(load.Id, LoadImageNode.OutputPort, gray.Id, GrayscaleNode.InputPort);
        graph.Connect(gray.Id, GrayscaleNode.OutputPort, blur.Id, GaussianBlurNode.InputPort);
        return (graph, load, blur);
    }

    [Fact]
    public async Task SaveAndLoad_ThroughFile_RestoresEverything()
    {
        var (graph, load, blur) = BuildPipeline();
        var positions = new Dictionary<Guid, NodePosition> { [blur.Id] = new(300, 120) };
        string projectFile = Path.Combine(_projectDirectory, "pipeline.vngraph");

        GraphDocument saved = GraphSerializer.ToDocument(graph, _registry, _projectDirectory, positions);
        await GraphDocumentFile.SaveAsync(projectFile, saved);
        GraphDocument loadedDocument = await GraphDocumentFile.LoadAsync(projectFile);
        GraphLoadResult result = GraphSerializer.FromDocument(loadedDocument, _registry, _projectDirectory);

        // Same nodes (ids, types, order), same wires.
        Assert.Equal(graph.Nodes.Select(n => (n.Id, n.GetType())), result.Graph.Nodes.Select(n => (n.Id, n.GetType())));
        Assert.Equal(graph.Connections, result.Graph.Connections);

        // Parameters.
        var loadedBlur = (GaussianBlurNode)result.Graph.FindNode(blur.Id)!;
        Assert.Equal((2.5, 3), (loadedBlur.Sigma, loadedBlur.KernelRadius));
        var loadedLoad = (LoadImageNode)result.Graph.FindNode(load.Id)!;
        Assert.Equal(load.FilePath, loadedLoad.FilePath); // full path again after loading

        // Editor data and no surprises.
        Assert.Equal(new NodePosition(300, 120), result.Positions[blur.Id]);
        Assert.Equal(default, result.Positions[load.Id]);
        Assert.Empty(result.Warnings);

        // In the file the image path is relative, with '/', and parameter names are camelCase.
        string json = await File.ReadAllTextAsync(projectFile);
        Assert.Contains("\"filePath\": \"images/cells.png\"", json);
        Assert.Contains("\"sigma\": 2.5", json);
    }

    [Fact]
    public async Task Frames_RoundTripThroughTheFile()
    {
        var (graph, _, _) = BuildPipeline();
        var frame = new FrameDocument
        {
            Id = Guid.NewGuid(), Title = "Preprocessing", Text = "Gray + blur, \"before\" thresholding",
            Color = "Blue", X = -20, Y = 10, Width = 400, Height = 250
        };
        string projectFile = Path.Combine(_projectDirectory, "frames.vnproj");

        await GraphDocumentFile.SaveAsync(projectFile, GraphSerializer.ToDocument(graph, _registry, _projectDirectory, frames: [frame]));
        GraphLoadResult result = GraphSerializer.FromDocument(await GraphDocumentFile.LoadAsync(projectFile), _registry, _projectDirectory);

        FrameDocument loaded = Assert.Single(result.Frames);
        Assert.Equal((frame.Id, frame.Title, frame.Text, frame.Color), (loaded.Id, loaded.Title, loaded.Text, loaded.Color));
        Assert.Equal((frame.X, frame.Y, frame.Width, frame.Height), (loaded.X, loaded.Y, loaded.Width, loaded.Height));
    }

    [Fact]
    public async Task Comments_RoundTripThroughTheFile_AndFramesStayAsTheyWere()
    {
        var (graph, _, _) = BuildPipeline();
        var created = new DateTimeOffset(2026, 12, 10, 17, 42, 0, TimeSpan.Zero);
        var comment = new FrameDocument
        {
            Id = Guid.NewGuid(), Title = "Check the threshold", Text = "Too low on dark images",
            Kind = "Warning", Created = created, X = 5, Y = 6, Width = 240, Height = 80
        };
        var frame = new FrameDocument { Id = Guid.NewGuid(), Title = "Stage", Color = "Blue", Width = 300, Height = 200 };
        string projectFile = Path.Combine(_projectDirectory, "comments.vnproj");

        await GraphDocumentFile.SaveAsync(projectFile,
            GraphSerializer.ToDocument(graph, _registry, _projectDirectory, frames: [comment, frame]));
        GraphLoadResult result = GraphSerializer.FromDocument(await GraphDocumentFile.LoadAsync(projectFile), _registry, _projectDirectory);

        Assert.Equal(comment, result.Frames[0]); // a record: every field, the kind and the time included
        Assert.Equal((null, null), (result.Frames[1].Kind, result.Frames[1].Created));
        // A frame writes neither: files with frames only look exactly as before.
        string json = await File.ReadAllTextAsync(projectFile);
        Assert.Equal(1, json.Split("\"kind\"").Length - 1);
        Assert.Equal(1, json.Split("\"created\"").Length - 1);
    }

    [Fact]
    public void CopiedComment_KeepsItsKindAndTime()
    {
        var comment = new FrameDocument
        {
            Id = Guid.NewGuid(), Title = "Todo", Kind = "Todo", Created = DateTimeOffset.UnixEpoch, Width = 240, Height = 80
        };
        var document = new GraphDocument { Frames = [comment] };

        GraphDocument pasted = GraphFragments.WithNewIds(
            GraphFragments.Extract(document, new HashSet<Guid>(), new HashSet<Guid> { comment.Id }), 30, 40);

        FrameDocument copy = Assert.Single(pasted.Frames);
        Assert.NotEqual(comment.Id, copy.Id);
        Assert.Equal(comment with { Id = copy.Id, X = 30, Y = 40 }, copy);
    }

    [Fact]
    public void FileWithoutFrames_LoadsWithNone()
    {
        // A project saved before frames existed has no "frames" property at all.
        const string json = """{ "formatVersion": 1, "nodes": [], "connections": [] }""";
        GraphDocument document = JsonSerializer.Deserialize<GraphDocument>(json, GraphJsonOptions.Instance)!;

        Assert.Empty(GraphSerializer.FromDocument(document, _registry, null).Frames);
    }

    [Fact]
    public void FrameWithInvalidSize_IsRejected()
    {
        var document = new GraphDocument { Frames = [new FrameDocument { Id = Guid.NewGuid(), Width = 0, Height = 100 }] };

        Assert.Throws<InvalidDataException>(() => GraphSerializer.FromDocument(document, _registry, null));
    }

    [Fact]
    public void AllParameterTypes_RoundTrip()
    {
        NodeRegistry registry = NodeRegistry.FromTypes([typeof(AllParamsNode)]);
        var graph = new Graph();
        var node = graph.AddNode(new AllParamsNode
        {
            Number = 7.25, Count = -2, Enabled = true, Mode = TestMode.Second,
            Folder = Path.Combine(_projectDirectory, "out"), Note = "not saved"
        });

        GraphDocument document = GraphSerializer.ToDocument(graph, registry, _projectDirectory);
        var loaded = (AllParamsNode)GraphSerializer.FromDocument(document, registry, _projectDirectory).Graph.Nodes[0];

        Assert.Equal((7.25, -2, true, TestMode.Second), (loaded.Number, loaded.Count, loaded.Enabled, loaded.Mode));
        Assert.Equal(node.Folder, loaded.Folder);
        Assert.Equal("", loaded.Note); // properties without [Param] are not part of the state

        string state = document.Nodes[0].State.GetRawText();
        Assert.Contains("\"mode\": \"Second\"", state); // enums are stored by name
        Assert.Contains("\"folder\": \"out\"", state);
    }

    [Fact]
    public void PreviewedOutput_RoundTrips_AndIsLeftOutWhenDefault()
    {
        var graph = new Graph();
        var chosen = graph.AddNode(new SplitChannelsNode { PreviewOutputId = "c2" });
        var plain = graph.AddNode(new GrayscaleNode());

        GraphDocument document = GraphSerializer.ToDocument(graph, _registry, _projectDirectory);
        string json = JsonSerializer.Serialize(document, GraphJsonOptions.Instance);
        GraphDocument read = JsonSerializer.Deserialize<GraphDocument>(json, GraphJsonOptions.Instance)!;
        Graph loaded = GraphSerializer.FromDocument(read, _registry, _projectDirectory).Graph;

        Assert.Equal("c2", loaded.FindNode(chosen.Id)!.PreviewOutputId);
        Assert.Null(loaded.FindNode(plain.Id)!.PreviewOutputId);
        // Only the node with a choice writes it: files of other nodes look exactly as before.
        Assert.Equal(1, json.Split("\"preview\"").Length - 1);
    }

    [Fact]
    public void PreviewedOutput_ChangesNothingThatIsComputed()
    {
        var node = new GaussianBlurNode();
        long version = node.Version;

        node.PreviewOutputId = "out";

        Assert.Equal(version, node.Version); // no new version -> no recomputation of it or anything below
    }

    [Fact]
    public void PreviewedOutput_SurvivesCopyAndPaste()
    {
        var graph = new Graph();
        var chosen = graph.AddNode(new SplitChannelsNode { PreviewOutputId = "c3" });
        GraphDocument document = GraphSerializer.ToDocument(graph, _registry, _projectDirectory);

        GraphDocument pasted = GraphFragments.WithNewIds(GraphFragments.Extract(document, new HashSet<Guid> { chosen.Id }), 10, 10);

        Assert.Equal("c3", pasted.Nodes.Single().Preview);
    }

    [Fact]
    public async Task Undo_KeepsTheCacheOfUnchangedNodes_AndRecomputesWhatChanged()
    {
        var (graph, load, blur) = BuildPipeline();
        Directory.CreateDirectory(Path.GetDirectoryName(load.FilePath)!);
        using (var image = new Mat(40, 60, MatType.CV_8UC3, Scalar.All(90)))
        {
            ImageFile.Save(image, load.FilePath!);
        }
        await using var session = new EvaluationSession();
        using (EvaluationReport first = (await session.EvaluateAsync(graph))!)
        {
            Assert.Equal(3, first.Stats.Computed);
        }
        GraphDocument snapshot = GraphSerializer.ToDocument(graph, _registry, projectDirectory: null);

        // An undo restores the graph from its snapshot - here one where the blur's sigma differs.
        GraphLoadResult restored = GraphSerializer.FromDocument(snapshot, _registry, projectDirectory: null);
        ((GaussianBlurNode)restored.Graph.FindNode(blur.Id)!).Sigma = 1;
        int kept = GraphSerializer.KeepUnchangedVersions(restored.Graph, graph, _registry);

        Assert.Equal(2, kept); // Load and Grayscale; not the blur
        using (EvaluationReport afterUndo = (await session.EvaluateAsync(restored.Graph))!)
        {
            Assert.Equal(new EvaluationStats(Computed: 1, Reused: 2), afterUndo.Stats);
        }

        // Without it every node of a restored graph is new to the cache: all of it is computed again.
        GraphLoadResult plain = GraphSerializer.FromDocument(snapshot, _registry, projectDirectory: null);
        using (EvaluationReport again = (await session.EvaluateAsync(plain.Graph))!)
        {
            Assert.Equal(3, again.Stats.Computed);
        }
    }

    [Fact]
    public void MissingParameterInFile_KeepsDefault()
    {
        var (graph, _, blur) = BuildPipeline();
        GraphDocument document = GraphSerializer.ToDocument(graph, _registry, _projectDirectory);
        NodeDocument blurDocument = document.Nodes.Single(n => n.Id == blur.Id);
        int index = document.Nodes.IndexOf(blurDocument);
        document.Nodes[index] = new NodeDocument
        {
            Id = blur.Id, TypeId = blurDocument.TypeId,
            State = JsonSerializer.SerializeToElement(new { sigma = 4.0 }) // no kernelRadius: e.g. an older file
        };

        GraphLoadResult result = GraphSerializer.FromDocument(document, _registry, _projectDirectory);

        var loaded = (GaussianBlurNode)result.Graph.FindNode(blur.Id)!;
        Assert.Equal((4.0, 0), (loaded.Sigma, loaded.KernelRadius));
    }

    [Fact]
    public void UnknownParameter_IsWarningNotError()
    {
        GraphDocument document = SingleBlurDocument(new { sigma = 3.0, removedOption = true });

        GraphLoadResult result = GraphSerializer.FromDocument(document, _registry, _projectDirectory);

        Assert.Equal(3.0, ((GaussianBlurNode)result.Graph.Nodes[0]).Sigma);
        Assert.Contains("removedOption", Assert.Single(result.Warnings));
    }

    [Fact]
    public void WrongParameterType_Throws()
    {
        GraphDocument document = SingleBlurDocument(new { sigma = "large" });

        Assert.Throws<InvalidDataException>(() => GraphSerializer.FromDocument(document, _registry, _projectDirectory));
    }

    [Fact]
    public void NumberOutsideItsRange_IsSetToTheLimit_WithAWarning()
    {
        // The panel never writes these; a hand-edited (or hostile) file can - a radius of two billion would hang the app.
        GraphDocument document = SingleBlurDocument(new { sigma = 1e9, kernelRadius = -2_000_000_000 });

        GraphLoadResult result = GraphSerializer.FromDocument(document, _registry, _projectDirectory);

        var blur = (GaussianBlurNode)result.Graph.Nodes[0];
        Assert.Equal((20.0, 0), (blur.Sigma, blur.KernelRadius));
        Assert.Equal(2, result.Warnings.Count(w => w.Contains("nearest limit")));
    }

    [Fact]
    public void EnumValueThatDoesNotExist_Throws()
    {
        // The enum converter takes numbers too: 999 is valid JSON for an enum, but no value of it.
        var node = new NodeDocument
        {
            Id = Guid.NewGuid(),
            TypeId = _registry.GetDescriptorOf<VisionNodes.Core.Nodes.Morphology.MorphologyNode>().TypeId,
            State = JsonSerializer.SerializeToElement(new { operation = 999 })
        };

        var ex = Assert.Throws<InvalidDataException>(() =>
            GraphSerializer.FromDocument(new GraphDocument { Nodes = [node] }, _registry, _projectDirectory));
        Assert.Contains("999", ex.Message);
    }

    [Fact]
    public void UnknownNodeType_Throws()
    {
        var document = new GraphDocument
        {
            Nodes = [new NodeDocument { Id = Guid.NewGuid(), TypeId = "future.magic", State = JsonSerializer.SerializeToElement(new { }) }]
        };

        var ex = Assert.Throws<InvalidDataException>(() => GraphSerializer.FromDocument(document, _registry, _projectDirectory));
        Assert.Contains("future.magic", ex.Message);
    }

    [Fact]
    public void BrokenConnection_Throws()
    {
        var (graph, _, _) = BuildPipeline();
        GraphDocument document = GraphSerializer.ToDocument(graph, _registry, _projectDirectory);
        ConnectionDocument c = document.Connections[0];
        document.Connections[0] = new ConnectionDocument
        {
            SourceNodeId = c.SourceNodeId, SourcePortId = "renamed-port",
            TargetNodeId = c.TargetNodeId, TargetPortId = c.TargetPortId
        };

        Assert.Throws<InvalidDataException>(() => GraphSerializer.FromDocument(document, _registry, _projectDirectory));
    }

    [Fact]
    public void UnregisteredNodeClass_CannotBeSaved()
    {
        var graph = new Graph();
        graph.AddNode(new VisionNodes.Core.Tests.Model.ImageSourceNode()); // test double without [Node]

        Assert.Throws<InvalidOperationException>(() => GraphSerializer.ToDocument(graph, _registry, _projectDirectory));
    }

    [Fact]
    public void WithoutProjectDirectory_PathsStayAbsolute()
    {
        // In-memory snapshots (undo history) must not depend on where the project is saved.
        var (graph, load, _) = BuildPipeline();

        GraphDocument document = GraphSerializer.ToDocument(graph, _registry, projectDirectory: null);
        var restored = (LoadImageNode)GraphSerializer.FromDocument(document, _registry, projectDirectory: null)
            .Graph.FindNode(load.Id)!;

        Assert.Contains(load.FilePath!.Replace("\\", "\\\\"), document.Nodes[0].State.GetRawText());
        Assert.Equal(load.FilePath, restored.FilePath);
    }

    private static GraphDocument SingleBlurDocument(object state) => new()
    {
        Nodes = [new NodeDocument { Id = Guid.NewGuid(), TypeId = "filter.gaussian-blur", State = JsonSerializer.SerializeToElement(state) }]
    };
}
