using System.Text.Json;
using OpenCvSharp;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Groups;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.Conversion;
using VisionNodes.Core.Nodes.Filters;
using VisionNodes.Core.Nodes.IO;
using VisionNodes.Core.Nodes.Thresholding;
using VisionNodes.Core.Registry;
using VisionNodes.Core.Serialization;
using VisionNodes.Core.Templates;

namespace VisionNodes.Core.Tests.Groups;

public class GroupTests
{
    private static readonly NodeRegistry Registry = NodeRegistry.CreateDefault();

    /// <summary>A 32x32 colour gradient: something Otsu can really split (unlike a flat image).</summary>
    private sealed class GradientNode : Node
    {
        public GradientNode() => AddOutput("out", "Image", PortType.Image);

        protected override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
        {
            Mat image = outputs.CreateImage("out");
            image.Create(32, 32, MatType.CV_8UC3);
            for (int y = 0; y < 32; y++)
            {
                for (int x = 0; x < 32; x++)
                {
                    image.Set(y, x, new Vec3b((byte)(x * 8), (byte)(y * 8), (byte)((x + y) * 4)));
                }
            }
        }
    }

    /// <summary>gradient -> Grayscale -> Gaussian blur -> Otsu -> Output, everything in the main graph.</summary>
    private sealed class Pipeline
    {
        public Graph Graph { get; } = new();
        public Node Source { get; }
        public GrayscaleNode Gray { get; }
        public GaussianBlurNode Blur { get; }
        public OtsuThresholdNode Otsu { get; }
        public OutputNode Output { get; }

        public Pipeline(Node? source = null)
        {
            Source = Graph.AddNode(source ?? new GradientNode());
            Gray = Graph.AddNode(new GrayscaleNode());
            Blur = Graph.AddNode(new GaussianBlurNode());
            Otsu = Graph.AddNode(new OtsuThresholdNode());
            Output = Graph.AddNode(new OutputNode());
            Connect(Graph, Source, "out", Gray, GrayscaleNode.InputPort);
            Connect(Graph, Gray, GrayscaleNode.OutputPort, Blur, GaussianBlurNode.InputPort);
            Connect(Graph, Blur, GaussianBlurNode.OutputPort, Otsu, ThresholdNodeBase.InputPort);
            Connect(Graph, Otsu, ThresholdNodeBase.MaskPort, Output, OutputNode.InputPort);
        }
    }

    // ---- grouping ----

    [Fact]
    public void Group_TakesThePlaceOfTheSelection_WithTheSameWiresOutside()
    {
        var p = new Pipeline();

        GroupNode group = Grouping.Group(p.Graph, [p.Blur.Id, p.Otsu.Id], "Segment");

        Assert.Equal([p.Source.Id, p.Gray.Id, p.Output.Id, group.Id], p.Graph.Nodes.Select(n => n.Id));
        Assert.Equal("Segment", group.Name);
        Assert.Single(group.Inputs);
        Assert.Single(group.Outputs);
        Assert.NotNull(p.Graph.Connections.SingleOrDefault(c => c.SourceNodeId == p.Gray.Id && c.TargetNodeId == group.Id));
        Assert.NotNull(p.Graph.Connections.SingleOrDefault(c => c.SourceNodeId == group.Id && c.TargetNodeId == p.Output.Id));
        // Inside: the same node instances between the two connection points.
        Assert.Same(p.Blur, group.Inner.FindNode(p.Blur.Id));
        Assert.Equal(4, group.Inner.Nodes.Count);
    }

    [Fact]
    public void OneOutsideOutput_FeedingSeveralInnerNodes_IsOneGroupInput()
    {
        var graph = new Graph();
        var source = graph.AddNode(new GradientNode());
        var a = graph.AddNode(new GaussianBlurNode());
        var b = graph.AddNode(new MedianBlurNode());
        Connect(graph, source, "out", a, GaussianBlurNode.InputPort);
        Connect(graph, source, "out", b, MedianBlurNode.InputPort);

        GroupNode group = Grouping.Group(graph, [a.Id, b.Id]);

        Assert.Single(group.Inputs);
        Assert.Equal(2, group.Inner.Connections.Count(c => c.SourceNodeId == group.InputNode.Id));
    }

    [Fact]
    public void GroupInput_IsAsWideAsTheContentAllows()
    {
        // A blur accepts colour (even though gray arrives now); Otsu needs gray.
        var blurOnly = new Pipeline();
        GroupNode blurGroup = Grouping.Group(blurOnly.Graph, [blurOnly.Blur.Id]);
        var blurAndOtsu = new Pipeline();
        GroupNode otsuGroup = Grouping.Group(blurAndOtsu.Graph, [blurAndOtsu.Blur.Id, blurAndOtsu.Otsu.Id]);

        Assert.Equal(PortType.Image, blurGroup.Inputs[0].Type);
        Assert.Equal(PortType.GrayImage, otsuGroup.Inputs[0].Type);
    }

    [Fact]
    public void GroupOutputType_FollowsWhatEntersTheGroup()
    {
        var p = new Pipeline();
        GroupNode group = Grouping.Group(p.Graph, [p.Blur.Id]); // gray -> [blur] -> Otsu
        Assert.Equal(PortType.GrayImage, p.Graph.GetOutputType(group.Id, group.Outputs[0].Id));

        // Colour into the group would make its output colour - which Otsu outside cannot take.
        ConnectResult result = p.Graph.Connect(p.Source.Id, "out", group.Id, group.Inputs[0].Id, replaceExisting: true);

        Assert.False(result.IsSuccess);
        Assert.Equal(ConnectionError.BreaksDownstreamTypes, result.Error);
    }

    [Fact]
    public void ConnectionPoints_CannotBeGrouped_NorBypassed()
    {
        var p = new Pipeline();
        GroupNode group = Grouping.Group(p.Graph, [p.Blur.Id, p.Otsu.Id]);

        Assert.Throws<ArgumentException>(() => Grouping.Group(group.Inner, [group.InputNode.Id]));
        Assert.False(group.Inner.TrySetBypassed(group.OutputNode.Id, true, out string? problem));
        Assert.NotNull(problem);
    }

    // ---- editing inside: the wires outside must stay valid ----

    [Fact]
    public void WireInside_ThatWouldBreakAWireOutside_IsRejected()
    {
        var p = new Pipeline();
        GroupNode group = Grouping.Group(p.Graph, [p.Blur.Id]); // gray -> [blur] -> Otsu (needs gray)
        var colour = group.Inner.AddNode(new GradientNode());

        // Colour straight into the group's output: Otsu outside would get colour.
        ConnectResult result = group.Inner.Connect(colour.Id, "out", group.OutputNode.Id, group.Outputs[0].Id, replaceExisting: true);

        Assert.False(result.IsSuccess);
        Assert.Contains("Outside the group", result.Message);
        // Nothing changed: the blur still feeds the group's output.
        Assert.Equal(p.Blur.Id, group.Inner.GetInputConnection(group.OutputNode.Id, group.Outputs[0].Id)!.SourceNodeId);
        Assert.False(group.Inner.CanConnect(colour.Id, "out", group.OutputNode.Id, group.Outputs[0].Id, replaceExisting: true).IsSuccess);
    }

    [Fact]
    public void BypassInside_ThatWouldBreakAWireOutside_IsRejected_WithoutANewVersion()
    {
        // colour -> [Grayscale] -> Otsu: bypassed inside, the group would pass colour to Otsu.
        var graph = new Graph();
        var source = graph.AddNode(new GradientNode());
        var gray = graph.AddNode(new GrayscaleNode());
        var otsu = graph.AddNode(new OtsuThresholdNode());
        Connect(graph, source, "out", gray, GrayscaleNode.InputPort);
        Connect(graph, gray, GrayscaleNode.OutputPort, otsu, ThresholdNodeBase.InputPort);
        GroupNode group = Grouping.Group(graph, [gray.Id]);
        long version = gray.Version;

        Assert.False(group.Inner.TrySetBypassed(gray.Id, true, out string? problem));

        Assert.Contains("Outside the group", problem);
        Assert.False(gray.IsBypassed);
        Assert.Equal(version, gray.Version);
    }

    [Fact]
    public void WireInside_ThatFits_IsAccepted()
    {
        var p = new Pipeline();
        GroupNode group = Grouping.Group(p.Graph, [p.Blur.Id, p.Otsu.Id]); // gray -> [blur -> Otsu] -> Output
        var median = group.Inner.AddNode(new MedianBlurNode());

        Assert.True(group.Inner.Connect(group.InputNode.Id, group.Inputs[0].Id, median.Id, MedianBlurNode.InputPort).IsSuccess);
        Assert.True(group.Inner.Connect(median.Id, MedianBlurNode.OutputPort, group.OutputNode.Id, group.Outputs[0].Id,
            replaceExisting: true).IsSuccess); // the Output node outside accepts any image
    }

    // ---- ports added and removed by the user ----

    [Fact]
    public void AddedOutput_CarriesAnyResultOfTheContent()
    {
        var p = new Pipeline();
        GroupNode group = Grouping.Group(p.Graph, [p.Blur.Id, p.Otsu.Id]);

        // E.g. a count from inside, which nothing outside used yet when the group was made.
        GroupPort port = group.AddGroupOutput("Result", PortType.Image);
        Assert.Equal("Result", port.Name);
        Assert.True(group.Inner.Connect(p.Blur.Id, GaussianBlurNode.OutputPort, group.OutputNode.Id, port.Id).IsSuccess);

        Assert.Equal(PortType.GrayImage, p.Graph.GetOutputType(group.Id, port.Id));
        Assert.Equal(2, group.Outputs.Count);
        Assert.Equal(2, group.OutputNode.Inputs.Count);
    }

    [Fact]
    public void AddedInput_FeedsTheContent_AndGetsUniqueIdAndName()
    {
        var p = new Pipeline();
        GroupNode group = Grouping.Group(p.Graph, [p.Blur.Id]);
        var median = group.Inner.AddNode(new MedianBlurNode());

        GroupPort port = group.AddGroupInput(group.Inputs[0].DisplayName, PortType.Image);

        Assert.NotEqual(group.Inputs[0].Id, port.Id);
        Assert.NotEqual(group.Inputs[0].DisplayName, port.Name);
        Assert.True(group.Inner.Connect(group.InputNode.Id, port.Id, median.Id, MedianBlurNode.InputPort).IsSuccess);
        Assert.True(p.Graph.Connect(p.Source.Id, "out", group.Id, port.Id).IsSuccess); // colour: the port says Image
    }

    [Fact]
    public void RemovedPort_TakesItsWiresAlong_InsideAndOutside()
    {
        var p = new Pipeline();
        GroupNode group = Grouping.Group(p.Graph, [p.Blur.Id]);
        string input = group.Inputs[0].Id, output = group.Outputs[0].Id;

        Assert.True(group.RemoveGroupPort(input));
        Assert.True(group.RemoveGroupPort(output));

        Assert.Empty(group.Inputs);
        Assert.Empty(group.InputNode.Outputs);
        Assert.Empty(group.OutputNode.Inputs);
        Assert.DoesNotContain(p.Graph.Connections, c => c.SourceNodeId == group.Id || c.TargetNodeId == group.Id);
        Assert.DoesNotContain(group.Inner.Connections, c => c.SourceNodeId == group.InputNode.Id);
        Assert.False(group.RemoveGroupPort("nonsense"));
    }

    [Fact]
    public void RenamedPort_ChangesOnTheGroupAndInside_KeepsItsIdAndWires()
    {
        var p = new Pipeline();
        GroupNode group = Grouping.Group(p.Graph, [p.Blur.Id]);
        string id = group.Outputs[0].Id;
        GroupPort second = group.AddGroupOutput("Spare", PortType.Number);

        Assert.Equal("Smoothed", group.RenameGroupPort(id, "  Smoothed "));
        Assert.Equal("smoothed 2", group.RenameGroupPort(second.Id, "smoothed")); // unique per side (ignoring case)

        Assert.Equal("Smoothed", group.FindOutput(id)!.DisplayName);
        Assert.Equal("Smoothed", group.OutputNode.FindInput(id)!.DisplayName);
        Assert.NotNull(p.Graph.Connections.SingleOrDefault(c => c.SourceNodeId == group.Id && c.SourcePortId == id));
        Assert.Null(group.RenameGroupPort("nonsense", "x"));
    }

    [Fact]
    public void PortsUnusedInside_AreTheOnesWithoutAnInnerWire()
    {
        var p = new Pipeline();
        GroupNode group = Grouping.Group(p.Graph, [p.Blur.Id]);
        GroupPort extra = group.AddGroupOutput("Spare", PortType.Number);

        Assert.Equal([extra.Id], group.PortsUnusedInside());
    }

    [Fact]
    public void AddedPorts_SurviveTheProjectFile()
    {
        var graph = new Graph();
        var gray = graph.AddNode(new GrayscaleNode());
        var blur = graph.AddNode(new GaussianBlurNode());
        Connect(graph, gray, GrayscaleNode.OutputPort, blur, GaussianBlurNode.InputPort);
        GroupNode group = Grouping.Group(graph, [blur.Id]);
        GroupPort added = group.AddGroupOutput("Copy", PortType.GrayImage);
        Assert.True(group.Inner.Connect(blur.Id, GaussianBlurNode.OutputPort, group.OutputNode.Id, added.Id).IsSuccess);

        GraphLoadResult loaded = GraphSerializer.FromDocument(GraphSerializer.ToDocument(graph, Registry, null), Registry, null);

        var copy = (GroupNode)loaded.Graph.FindNode(group.Id)!;
        Assert.Equal(group.Outputs.Select(o => o.Id), copy.Outputs.Select(o => o.Id));
        Assert.NotNull(copy.Inner.GetInputConnection(copy.OutputNode.Id, added.Id));
    }

    [Fact]
    public void Snapshot_KeepsItsPorts_WhenTheGroupChangesLater()
    {
        // Copy-on-write: a bypassed group in a running evaluation must not see ports appear under it.
        var p = new Pipeline();
        GroupNode group = Grouping.Group(p.Graph, [p.Blur.Id]);
        Assert.True(p.Graph.TrySetBypassed(group.Id, true, out _));
        GraphSnapshot snapshot = p.Graph.CreateSnapshot();

        group.AddGroupOutput("Later", PortType.Number);

        Assert.Single(snapshot.Nodes.Single(n => n.Id == group.Id).Outputs);
    }

    // ---- evaluation ----

    [Fact]
    public void GroupedPipeline_ComputesExactlyWhatTheFlatOneComputed()
    {
        var flat = new Pipeline();
        using EvaluationCache before = GraphEvaluator.Evaluate(flat.Graph);
        using Mat expected = before.GetImage(flat.Otsu.Id, ThresholdNodeBase.MaskPort)!.Clone();

        var grouped = new Pipeline();
        GroupNode inner = Grouping.Group(grouped.Graph, [grouped.Blur.Id, grouped.Otsu.Id]);
        Grouping.Group(grouped.Graph, [grouped.Gray.Id, inner.Id]); // a group inside a group
        using EvaluationCache after = GraphEvaluator.Evaluate(grouped.Graph);

        Mat actual = after.GetImage(grouped.Otsu.Id, ThresholdNodeBase.MaskPort)!;
        Assert.Equal(0, Cv2.Norm(expected, actual, NormTypes.L1));
    }

    [Fact]
    public void Snapshot_ContainsOnlyRealNodes_AndTheGroupsOutputIsAnAlias()
    {
        var p = new Pipeline();
        GroupNode group = Grouping.Group(p.Graph, [p.Blur.Id, p.Otsu.Id]);

        GraphSnapshot snapshot = p.Graph.CreateSnapshot();

        Assert.DoesNotContain(snapshot.Nodes, n => n is GroupNode or GroupInputNode or GroupOutputNode);
        Assert.Equal(5, snapshot.Nodes.Count);
        Assert.Equal(p.Gray.Id, snapshot.GetInputConnection(p.Blur.Id, GaussianBlurNode.InputPort)!.SourceNodeId);
        Assert.Equal(new OutputRef(p.Otsu.Id, ThresholdNodeBase.MaskPort),
            snapshot.ResolveAlias(new OutputRef(group.Id, group.Outputs[0].Id)));
        Assert.Equal(new HashSet<Guid> { p.Blur.Id, p.Otsu.Id }, snapshot.GroupMembers[group.Id].ToHashSet()); // ids are random: compare as sets
    }

    [Fact]
    public async Task Report_AnswersForTheGroup_ThroughItsContent()
    {
        var p = new Pipeline();
        GroupNode group = Grouping.Group(p.Graph, [p.Blur.Id, p.Otsu.Id]);
        var groupOutput = new OutputRef(group.Id, group.Outputs[0].Id);
        await using var session = new EvaluationSession(thumbnailSize: 16);

        using EvaluationReport? report = await session.EvaluateAsync(p.Graph, groupOutput);

        Assert.NotNull(report);
        Assert.Equal(NodeStatus.Succeeded, report.GetOutcome(group.Id)!.Status);
        Assert.NotNull(report.GetDuration(group.Id));
        Assert.NotNull(report.GetThumbnail(group.Id, group.Outputs[0].Id));
        using Mat? image = report.TakeFullResolution(groupOutput);
        Assert.Equal(new Size(32, 32), image!.Size());
    }

    [Fact]
    public void MissingWireInside_SkipsTheNodeInside()
    {
        var p = new Pipeline();
        GroupNode group = Grouping.Group(p.Graph, [p.Blur.Id, p.Otsu.Id]);
        group.Inner.Disconnect(group.Inner.Connections.Single(c => c.TargetNodeId == p.Blur.Id)); // blur gets nothing

        using EvaluationCache cache = new();
        GraphSnapshot snapshot = p.Graph.CreateSnapshot();
        GraphEvaluator.Evaluate(snapshot, cache);

        Assert.Equal(NodeStatus.Skipped, cache.GetOutcome(p.Blur.Id)!.Status);
    }

    [Fact]
    public void BypassedGroup_StaysOneNode_AndPassesItsInputOn()
    {
        var p = new Pipeline();
        GroupNode group = Grouping.Group(p.Graph, [p.Blur.Id]);

        Assert.True(p.Graph.TrySetBypassed(group.Id, true, out _));
        GraphSnapshot snapshot = p.Graph.CreateSnapshot();
        using EvaluationCache cache = new();
        GraphEvaluator.Evaluate(snapshot, cache);

        Assert.Contains(snapshot.Nodes, n => n.Id == group.Id);
        Assert.DoesNotContain(snapshot.Nodes, n => n.Id == p.Blur.Id);
        Assert.Equal(NodeStatus.Bypassed, cache.GetOutcome(group.Id)!.Status);
        Assert.Equal(0, Cv2.Norm(cache.GetImage(p.Gray.Id, GrayscaleNode.OutputPort)!,
            cache.GetImage(group.Id, group.Outputs[0].Id)!, NormTypes.L1));
    }

    // ---- ungrouping ----

    [Fact]
    public void Ungroup_RestoresTheOriginalWiring()
    {
        var p = new Pipeline();
        HashSet<Connection> original = p.Graph.Connections.ToHashSet();
        GroupNode inner = Grouping.Group(p.Graph, [p.Blur.Id, p.Otsu.Id]);
        GroupNode outer = Grouping.Group(p.Graph, [p.Gray.Id, inner.Id]);

        Assert.True(Grouping.TryUngroup(p.Graph, outer.Id, out IReadOnlyList<Node> moved, out _));
        Assert.Equal(2, moved.Count);
        Assert.True(Grouping.TryUngroup(p.Graph, inner.Id, out _, out _));

        Assert.Equal(original, p.Graph.Connections.ToHashSet());
        Assert.Equal(5, p.Graph.Nodes.Count);
    }

    [Fact]
    public void Ungroup_OfABypassedGroup_TurnsTheBypassOffFirst()
    {
        var p = new Pipeline();
        GroupNode group = Grouping.Group(p.Graph, [p.Blur.Id]);
        Assert.True(p.Graph.TrySetBypassed(group.Id, true, out _));

        Assert.True(Grouping.TryUngroup(p.Graph, group.Id, out _, out _));

        Assert.False(p.Blur.IsBypassed);
        Assert.Equal(p.Blur.Id, p.Graph.GetInputConnection(p.Otsu.Id, ThresholdNodeBase.InputPort)!.SourceNodeId);
    }

    // ---- exposed parameters ----

    [Fact]
    public void ExposedParameter_MustBelongToANodeInside()
    {
        var p = new Pipeline();
        GroupNode group = Grouping.Group(p.Graph, [p.Blur.Id, p.Otsu.Id]);

        Assert.True(group.Expose(p.Blur.Id, nameof(GaussianBlurNode.Sigma)));
        Assert.False(group.Expose(p.Blur.Id, nameof(GaussianBlurNode.Sigma))); // already shown
        Assert.Throws<ArgumentException>(() => group.Expose(p.Gray.Id, "anything"));
        Assert.True(group.Unexpose(p.Blur.Id, nameof(GaussianBlurNode.Sigma)));
        Assert.Empty(group.Exposed);
    }

    // ---- project file, copies, templates ----

    [Fact]
    public void ProjectFile_RoundTrip_KeepsGroupsWithEverythingInside()
    {
        var graph = new Graph();
        var load = graph.AddNode(new LoadImageNode());
        var gray = graph.AddNode(new GrayscaleNode());
        var blur = graph.AddNode(new GaussianBlurNode { Sigma = 3 });
        var otsu = graph.AddNode(new OtsuThresholdNode());
        var output = graph.AddNode(new OutputNode());
        Connect(graph, load, LoadImageNode.OutputPort, gray, GrayscaleNode.InputPort);
        Connect(graph, gray, GrayscaleNode.OutputPort, blur, GaussianBlurNode.InputPort);
        Connect(graph, blur, GaussianBlurNode.OutputPort, otsu, ThresholdNodeBase.InputPort);
        Connect(graph, otsu, ThresholdNodeBase.MaskPort, output, OutputNode.InputPort);
        GroupNode inner = Grouping.Group(graph, [blur.Id, otsu.Id], "Segment");
        inner.Expose(blur.Id, nameof(GaussianBlurNode.Sigma));
        GroupNode outer = Grouping.Group(graph, [gray.Id, inner.Id], "Outer");
        var positions = new Dictionary<Guid, NodePosition> { [blur.Id] = new(11, 22), [outer.Id] = new(33, 44) };
        var frames = new Dictionary<Guid, IReadOnlyList<FrameDocument>>
        {
            [inner.Id] = [new FrameDocument { Id = Guid.NewGuid(), Title = "inside", Width = 10, Height = 10 }]
        };

        string json = JsonSerializer.Serialize(GraphSerializer.ToDocument(graph, Registry, null, positions, groupFrames: frames),
            GraphJsonOptions.Instance);
        GraphLoadResult loaded = GraphSerializer.FromDocument(
            JsonSerializer.Deserialize<GraphDocument>(json, GraphJsonOptions.Instance)!, Registry, null);

        var outerCopy = (GroupNode)loaded.Graph.FindNode(outer.Id)!;
        var innerCopy = (GroupNode)outerCopy.Inner.FindNode(inner.Id)!;
        Assert.Equal("Segment", innerCopy.Name);
        Assert.Equal(3, ((GaussianBlurNode)innerCopy.Inner.FindNode(blur.Id)!).Sigma);
        Assert.Equal([new ExposedParameter(blur.Id, nameof(GaussianBlurNode.Sigma))], innerCopy.Exposed);
        Assert.Equal(inner.Inputs, innerCopy.Inputs);
        Assert.Equal(new NodePosition(11, 22), loaded.Positions[blur.Id]);
        Assert.Equal(new NodePosition(33, 44), loaded.Positions[outer.Id]);
        Assert.Equal("inside", loaded.GroupFrames[inner.Id].Single().Title);
        Assert.Equal(graph.CreateSnapshot().Connections.ToHashSet(), loaded.Graph.CreateSnapshot().Connections.ToHashSet());
    }

    [Fact]
    public void ProjectFile_WithAConnectionPointOutsideAGroup_IsRejected()
    {
        var document = new GraphDocument
        {
            Nodes = [new NodeDocument { Id = Guid.NewGuid(), TypeId = "group.input", State = JsonSerializer.SerializeToElement(new { }) }]
        };

        Assert.Throws<InvalidDataException>(() => GraphSerializer.FromDocument(document, Registry, null));
    }

    [Fact]
    public void PastedCopyOfAGroup_GetsNewIdsInside_AndEvaluatesNextToTheOriginal()
    {
        var p = new Pipeline(new LoadImageNode());
        GroupNode group = Grouping.Group(p.Graph, [p.Blur.Id, p.Otsu.Id]);
        group.Expose(p.Blur.Id, nameof(GaussianBlurNode.Sigma));
        GraphDocument document = GraphSerializer.ToDocument(p.Graph, Registry, null);

        GraphDocument copy = GraphFragments.WithNewIds(GraphFragments.Extract(document, new HashSet<Guid> { group.Id }), 10, 10);
        GroupDocument copied = copy.Nodes.Single().Group!;

        HashSet<Guid> originalIds = AllIds(document);
        Assert.All(AllIds(copy), id => Assert.DoesNotContain(id, originalIds));
        Assert.Contains(copied.Graph.Nodes, n => n.Id == copied.InputNodeId);
        Assert.Contains(copied.Graph.Nodes, n => n.Id == copied.Exposed.Single().NodeId);

        // Both in one graph: the flattened snapshot must not see one id twice.
        GraphLoadResult pasted = GraphSerializer.FromDocument(copy, Registry, null);
        Node pastedGroup = pasted.Graph.Nodes.Single();
        pasted.Graph.RemoveNode(pastedGroup.Id);
        p.Graph.AddNode(pastedGroup);
        GraphSnapshot snapshot = p.Graph.CreateSnapshot();
        Assert.Equal(snapshot.Nodes.Count, snapshot.Nodes.Select(n => n.Id).Distinct().Count());
    }

    [Fact]
    public void Template_DropsFilePaths_InsideGroupsToo()
    {
        var graph = new Graph();
        var load = graph.AddNode(new LoadImageNode { FilePath = Path.GetFullPath("secret.png") });
        var gray = graph.AddNode(new GrayscaleNode());
        Connect(graph, load, LoadImageNode.OutputPort, gray, GrayscaleNode.InputPort);
        GroupNode group = Grouping.Group(graph, [load.Id, gray.Id]);

        PipelineTemplate template = TemplateFactory.Create("t", "", GraphSerializer.ToDocument(graph, Registry, null),
            new HashSet<Guid> { group.Id }, Registry);

        Assert.DoesNotContain("secret.png", JsonSerializer.Serialize(template.Graph, GraphJsonOptions.Instance));
        Assert.Single(GraphSerializer.FromDocument(template.Graph, Registry, null).Graph.Nodes.OfType<GroupNode>());
    }

    // ---- registry ----

    [Fact]
    public void GroupNodes_AreRegistered_ButHidden()
    {
        Assert.All(new[] { GroupNode.TypeId, "group.input", "group.output" },
            id => Assert.True(Registry.Find(id)!.IsHidden));
        // Only the editor's own nodes are hidden: groups with their connection points, and reroute points - plus
        // the Camera, switched off for now (still registered, so old projects open).
        Assert.DoesNotContain(Registry.Nodes, d => d.IsHidden && d.Category is not ("Groups" or "Utility")
                                                   && d.NodeType != typeof(VisionNodes.Core.Nodes.IO.CameraNode));
    }

    private static HashSet<Guid> AllIds(GraphDocument document) =>
        document.Nodes.SelectMany(n => n.Group is { } g ? AllIds(g.Graph).Append(n.Id) : [n.Id]).ToHashSet();

    private static void Connect(Graph graph, Node from, string output, Node to, string input)
    {
        ConnectResult result = graph.Connect(from.Id, output, to.Id, input);
        Assert.True(result.IsSuccess, result.Message);
    }
}
