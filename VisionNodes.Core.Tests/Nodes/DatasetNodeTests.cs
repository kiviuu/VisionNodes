using OpenCvSharp;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.IO;
using VisionNodes.Core.Nodes.Segmentation;
using VisionNodes.Core.Registry;
using VisionNodes.Core.Serialization;

namespace VisionNodes.Core.Tests.Nodes;

/// <summary>The Dataset node itself: one optional input per class, the preview, wires on ports that go away.</summary>
public sealed class DatasetNodeTests
{
    private static readonly NodeRegistry Registry = NodeRegistry.CreateDefault();

    /// <summary>A label map 60 x 40 with one object (label 1) at (10, 20), 15 x 10.</summary>
    private sealed class LabelsNode : Node
    {
        public LabelsNode() => AddOutput("out", "Labels", PortType.Labels);

        protected override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
        {
            Mat labels = outputs.CreateImage("out");
            labels.Create(40, 60, MatType.CV_32SC1);
            labels.SetTo(Scalar.All(0));
            labels[new Rect(10, 20, 15, 10)].SetTo(Scalar.All(1));
        }
    }

    /// <summary>A dark 60 x 40 colour image.</summary>
    private sealed class DarkImageNode : Node
    {
        public DarkImageNode() => AddOutput("out", "Image", PortType.Image);

        protected override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
        {
            Mat image = outputs.CreateImage("out");
            image.Create(40, 60, MatType.CV_8UC3);
            image.SetTo(Scalar.All(20));
        }
    }

    [Fact]
    public void Classes_GiveOneNamedInputEach_KeepingTheFirstId()
    {
        var node = new DatasetNode { ClassName = "fire, smoke ,, steam" };

        Assert.Equal(["fire", "smoke", "steam"], node.Classes);
        Assert.Equal(["image", "objects", "objects2", "objects3"], node.Inputs.Select(p => p.Id));
        Assert.Equal(["fire", "smoke", "steam"], node.ClassInputs.Select(p => p.DisplayName));
        Assert.All(node.ClassInputs, p => Assert.True(p.Optional));

        node.ClassName = "flame";
        Assert.Equal(["image", "objects"], node.Inputs.Select(p => p.Id));
        Assert.Equal("flame", node.ClassInputs[0].DisplayName);
    }

    [Fact]
    public void AnUnconnectedClass_IsNoObjects_TheNodeStillRuns()
    {
        var graph = new Graph();
        var image = graph.AddNode(new DarkImageNode());
        var labels = graph.AddNode(new LabelsNode());
        var dataset = graph.AddNode(new DatasetNode { ClassName = "fire, smoke" });
        Assert.True(graph.Connect(image.Id, "out", dataset.Id, DatasetNode.ImagePort).IsSuccess);
        Assert.True(graph.Connect(labels.Id, "out", dataset.Id, DatasetNode.ObjectsPortOf(1)).IsSuccess); // smoke only

        using EvaluationCache cache = GraphEvaluator.Evaluate(graph);

        Assert.Equal(NodeStatus.Succeeded, cache.GetOutcome(dataset.Id)!.Status);
        Assert.Equal(1, cache.GetNumber(dataset.Id, DatasetNode.CountPort));
        // The preview: the box in the second class's colour (blue), exactly on the object's border.
        Mat preview = cache.GetImage(dataset.Id, DatasetNode.PreviewPort)!;
        Assert.Equal(new Vec3b(255, 128, 0), preview.At<Vec3b>(20, 10));
        Assert.Equal(new Vec3b(255, 128, 0), preview.At<Vec3b>(29, 24));
        Assert.Equal(new Vec3b(20, 20, 20), preview.At<Vec3b>(25, 17)); // inside: the picture itself
    }

    /// <summary>A Labels output whose node always fails.</summary>
    private sealed class FailingLabelsNode : Node
    {
        public FailingLabelsNode() => AddOutput("out", "Labels", PortType.Labels);

        protected override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("broken");
    }

    [Fact]
    public void AConnectedClassWithoutAValue_StillSkipsTheNode()
    {
        // Optional means "may stay unconnected" - not "may receive broken data": that would silently drop objects.
        var graph = new Graph();
        var image = graph.AddNode(new DarkImageNode());
        var broken = graph.AddNode(new FailingLabelsNode());
        var dataset = graph.AddNode(new DatasetNode());
        Assert.True(graph.Connect(image.Id, "out", dataset.Id, DatasetNode.ImagePort).IsSuccess);
        Assert.True(graph.Connect(broken.Id, "out", dataset.Id, DatasetNode.ObjectsPort).IsSuccess);

        using EvaluationCache cache = GraphEvaluator.Evaluate(graph);

        Assert.Equal(NodeStatus.Skipped, cache.GetOutcome(dataset.Id)!.Status);
    }

    [Fact]
    public void FewerClasses_RemoveTheWiresOfTheLastInputs()
    {
        var graph = new Graph();
        var labels = graph.AddNode(new LabelsNode());
        var dataset = graph.AddNode(new DatasetNode { ClassName = "fire, smoke" });
        Assert.True(graph.Connect(labels.Id, "out", dataset.Id, DatasetNode.ObjectsPortOf(0)).IsSuccess);
        Assert.True(graph.Connect(labels.Id, "out", dataset.Id, DatasetNode.ObjectsPortOf(1)).IsSuccess);

        dataset.ClassName = "fire";
        IReadOnlyList<Connection> removed = graph.DisconnectMissingPorts();

        Assert.Single(removed);
        Assert.Equal(DatasetNode.ObjectsPortOf(1), removed[0].TargetPortId);
        Assert.Single(graph.Connections);
    }

    [Fact]
    public void ProjectFile_KeepsTheWiresOfEveryClass()
    {
        var graph = new Graph();
        // Registered nodes only: the project file stores node types by their registry id.
        var source = graph.AddNode(new ConnectedComponentsNode());
        var dataset = graph.AddNode(new DatasetNode { ClassName = "fire, smoke" });
        Assert.True(graph.Connect(source.Id, ConnectedComponentsNode.LabelsPort, dataset.Id, DatasetNode.ObjectsPortOf(1)).IsSuccess);

        GraphDocument document = GraphSerializer.ToDocument(graph, Registry, projectDirectory: null);
        Graph loaded = GraphSerializer.FromDocument(document, Registry, projectDirectory: null).Graph;

        var restored = loaded.Nodes.OfType<DatasetNode>().Single();
        Assert.Equal(["fire", "smoke"], restored.Classes);
        Assert.NotNull(loaded.GetInputConnection(restored.Id, DatasetNode.ObjectsPortOf(1)));
    }
}
