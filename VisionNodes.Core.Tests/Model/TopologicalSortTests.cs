using VisionNodes.Core.Model;

namespace VisionNodes.Core.Tests.Model;

public class TopologicalSortTests
{
    private readonly Graph _graph = new();

    private void Link(Node from, Node to, string toPort = "in") =>
        Assert.True(_graph.Connect(from.Id, "out", to.Id, toPort).IsSuccess);

    [Fact]
    public void EmptyGraph_HasNoLayers()
    {
        Assert.Empty(TopologicalSort.Layers(_graph));
    }

    [Fact]
    public void Chain_GivesOneNodePerLayer()
    {
        var a = _graph.AddNode(new ImageSourceNode());
        var b = _graph.AddNode(new ImageFilterNode());
        var c = _graph.AddNode(new ImageFilterNode());
        Link(a, b);
        Link(b, c);

        Assert.Equal([a, b, c], TopologicalSort.Order(_graph));
    }

    [Fact]
    public void Order_DoesNotDependOnInsertionOrder()
    {
        // Nodes added "backwards": the consumer first, the source last.
        var c = _graph.AddNode(new ImageFilterNode());
        var b = _graph.AddNode(new ImageFilterNode());
        var a = _graph.AddNode(new ImageSourceNode());
        Link(a, b);
        Link(b, c);

        Assert.Equal([a, b, c], TopologicalSort.Order(_graph));
    }

    [Fact]
    public void Diamond_GroupsIndependentNodesInOneLayer()
    {
        //      +-> b --+
        //  a --|       +-> d
        //      +-> c --+
        var a = _graph.AddNode(new ImageSourceNode());
        var b = _graph.AddNode(new ImageFilterNode());
        var c = _graph.AddNode(new ImageFilterNode());
        var d = _graph.AddNode(new ImageBlendNode());
        Link(a, b);
        Link(a, c);
        Link(b, d, "a");
        Link(c, d, "b");

        var layers = TopologicalSort.Layers(_graph);

        Assert.Equal(3, layers.Count);
        Assert.Equal([a], layers[0]);
        Assert.Equal([b, c], layers[1]);
        Assert.Equal([d], layers[2]);
    }

    [Fact]
    public void NodeFedTwiceBySameSource_IsPlacedAfterIt()
    {
        var a = _graph.AddNode(new ImageSourceNode());
        var blend = _graph.AddNode(new ImageBlendNode());
        Link(a, blend, "a");
        Link(a, blend, "b");

        Assert.Equal([a, blend], TopologicalSort.Order(_graph));
    }

    [Fact]
    public void LayerIsDeterminedByLongestPath()
    {
        // a -> b -> d  and  a -> d : d must wait for b, so it is in layer 2, not 1.
        var a = _graph.AddNode(new ImageSourceNode());
        var b = _graph.AddNode(new ImageFilterNode());
        var d = _graph.AddNode(new ImageBlendNode());
        Link(a, b);
        Link(b, d, "a");
        Link(a, d, "b");

        var layers = TopologicalSort.Layers(_graph);

        Assert.Equal([d], layers[2]);
    }

    [Fact]
    public void UnconnectedNodes_AreInFirstLayer()
    {
        var a = _graph.AddNode(new ImageSourceNode());
        var lonelyFilter = _graph.AddNode(new ImageFilterNode());

        Assert.Equal([a, lonelyFilter], TopologicalSort.Layers(_graph)[0]);
    }

    [Fact]
    public void EveryConnection_GoesFromLowerToHigherLayer()
    {
        // Two independent chains plus a merge: a small "random-ish" graph.
        var s1 = _graph.AddNode(new ImageSourceNode());
        var s2 = _graph.AddNode(new ImageSourceNode());
        var f1 = _graph.AddNode(new ImageFilterNode());
        var f2 = _graph.AddNode(new ImageFilterNode());
        var f3 = _graph.AddNode(new ImageFilterNode());
        var m = _graph.AddNode(new ImageBlendNode());
        Link(s1, f1);
        Link(f1, f2);
        Link(s2, f3);
        Link(f2, m, "a");
        Link(f3, m, "b");

        var layers = TopologicalSort.Layers(_graph);
        var layerOf = new Dictionary<Guid, int>();
        for (int i = 0; i < layers.Count; i++)
        {
            foreach (Node node in layers[i])
            {
                layerOf[node.Id] = i;
            }
        }

        Assert.Equal(_graph.Nodes.Count, layerOf.Count); // every node exactly once
        Assert.All(_graph.Connections, c => Assert.True(layerOf[c.SourceNodeId] < layerOf[c.TargetNodeId]));
    }

    [Fact]
    public void RawListsWithCycle_Throw()
    {
        // Graph would never allow this, so build the lists by hand.
        var a = new ImageFilterNode();
        var b = new ImageFilterNode();
        Connection[] connections =
        [
            new(a.Id, "out", b.Id, "in"),
            new(b.Id, "out", a.Id, "in")
        ];

        Assert.Throws<InvalidOperationException>(() => TopologicalSort.Layers([a, b], connections));
    }

    [Fact]
    public void RawListsWithUnknownNode_Throw()
    {
        var a = new ImageSourceNode();
        Connection[] connections = [new(a.Id, "out", Guid.NewGuid(), "in")];

        Assert.Throws<ArgumentException>(() => TopologicalSort.Layers([a], connections));
    }
}
