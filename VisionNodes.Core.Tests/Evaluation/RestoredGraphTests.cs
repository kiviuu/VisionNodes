using OpenCvSharp;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;
using VisionNodes.Core.Registry;
using VisionNodes.Core.Serialization;

namespace VisionNodes.Core.Tests.Evaluation;

// Registered test nodes (with [Node]), so they can go through GraphSerializer like real ones.

[Node("test.constant-source", "Constant source")]
internal sealed class ConstantSourceNode : Node
{
    public ConstantSourceNode() => AddOutput("out", "Image", PortType.GrayImage);

    protected override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken) =>
        outputs.SetImage("out", new Mat(4, 4, MatType.CV_8UC1, Scalar.All(10)));
}

[Node("test.add", "Add")]
internal sealed class AddAmountNode : Node
{
    public AddAmountNode()
    {
        AddInput("in", "Image", PortType.Image);
        AddOutput("out", "Image", PortType.Image);
    }

    [Param("Amount")]
    public int Amount { get => _amount; set => SetParameter(ref _amount, value); }
    private int _amount;

    protected override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken) =>
        Cv2.Add(inputs.GetImage("in"), Scalar.All(Amount), outputs.CreateImage("out"));
}

/// <summary>
/// Undo and "Open project" rebuild the graph from a document: NEW node instances with the SAME ids.
/// The evaluation cache (keyed by id + version) must not mistake them for the old instances.
/// </summary>
public class RestoredGraphTests
{
    private static readonly NodeRegistry Registry =
        NodeRegistry.FromTypes([typeof(ConstantSourceNode), typeof(AddAmountNode)]);

    [Fact]
    public void RestoredNodeWithSameIdAndChangeCount_IsNotServedFromStaleCache()
    {
        // One graph, saved twice with different Amount values.
        var graph = new Graph();
        var source = graph.AddNode(new ConstantSourceNode());
        var add = graph.AddNode(new AddAmountNode());
        graph.Connect(source.Id, "out", add.Id, "in");
        add.Amount = 5;
        GraphDocument withFive = GraphSerializer.ToDocument(graph, Registry, projectDirectory: null);
        add.Amount = 9;
        GraphDocument withNine = GraphSerializer.ToDocument(graph, Registry, projectDirectory: null);

        // Both restored graphs: same ids, and in each the parameter was set exactly ONCE.
        // With a per-node "Version++" both "add" nodes would have version 1 - same id, same version,
        // different Amount - and the second evaluation would reuse the first result.
        Graph five = GraphSerializer.FromDocument(withFive, Registry, projectDirectory: null).Graph;
        Graph nine = GraphSerializer.FromDocument(withNine, Registry, projectDirectory: null).Graph;
        using var cache = new EvaluationCache();

        GraphEvaluator.Evaluate(five.CreateSnapshot(), cache);
        Assert.Equal(15, cache.GetImage(add.Id, "out")!.At<byte>(0, 0));

        EvaluationStats stats = GraphEvaluator.Evaluate(nine.CreateSnapshot(), cache);

        Assert.Equal(19, cache.GetImage(add.Id, "out")!.At<byte>(0, 0)); // fresh, not the stale 15
        Assert.Equal(new EvaluationStats(Computed: 1, Reused: 1), stats);  // the source is still reused
    }

    [Fact]
    public void EveryParameterChange_GetsANewVersion_AcrossNodes()
    {
        var first = new AddAmountNode { Amount = 1 };
        var second = new AddAmountNode { Amount = 1 };

        Assert.NotEqual(first.Version, second.Version);
    }
}
