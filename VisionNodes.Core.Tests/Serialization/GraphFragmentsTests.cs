using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.Conversion;
using VisionNodes.Core.Nodes.Filters;
using VisionNodes.Core.Nodes.IO;
using VisionNodes.Core.Registry;
using VisionNodes.Core.Serialization;

namespace VisionNodes.Core.Tests.Serialization;

public class GraphFragmentsTests
{
    private readonly NodeRegistry _registry = NodeRegistry.CreateDefault();

    /// <summary>load -> gray -> blur, at x = 0, 100, 200.</summary>
    private (GraphDocument Document, Guid Load, Guid Gray, Guid Blur) Pipeline()
    {
        var graph = new Graph();
        var load = graph.AddNode(new LoadImageNode());
        var gray = graph.AddNode(new GrayscaleNode());
        var blur = graph.AddNode(new GaussianBlurNode { Sigma = 3 });
        graph.Connect(load.Id, LoadImageNode.OutputPort, gray.Id, GrayscaleNode.InputPort);
        graph.Connect(gray.Id, GrayscaleNode.OutputPort, blur.Id, GaussianBlurNode.InputPort);
        var positions = new Dictionary<Guid, NodePosition>
        {
            [load.Id] = new(0, 10), [gray.Id] = new(100, 20), [blur.Id] = new(200, 30)
        };
        return (GraphSerializer.ToDocument(graph, _registry, null, positions), load.Id, gray.Id, blur.Id);
    }

    [Fact]
    public void Frames_AreExtracted_GetNewIds_AndMoveWithTheNodes()
    {
        var (graphDocument, _, gray, _) = Pipeline();
        var frame = new FrameDocument { Id = Guid.NewGuid(), Title = "Stage", Color = "Blue", X = -40, Y = -50, Width = 300, Height = 200 };
        var document = new GraphDocument { Nodes = graphDocument.Nodes, Connections = graphDocument.Connections, Frames = [frame] };

        GraphDocument fragment = GraphFragments.Extract(document, new HashSet<Guid> { gray }, new HashSet<Guid> { frame.Id });
        GraphDocument copy = GraphFragments.WithNewIds(fragment, dx: 10, dy: 20);

        Assert.Equal((-40.0, -50.0), GraphFragments.TopLeft(fragment)); // the frame's corner, not the node's
        FrameDocument pasted = Assert.Single(copy.Frames);
        Assert.NotEqual(frame.Id, pasted.Id);
        Assert.Equal(("Stage", "Blue", -30.0, -30.0, 300.0, 200.0),
            (pasted.Title, pasted.Color, pasted.X, pasted.Y, pasted.Width, pasted.Height));
    }

    [Fact]
    public void Extract_KeepsOnlyInternalConnections()
    {
        var (document, _, gray, blur) = Pipeline();

        GraphDocument fragment = GraphFragments.Extract(document, new HashSet<Guid> { gray, blur });

        Assert.Equal([gray, blur], fragment.Nodes.Select(n => n.Id));
        // load -> gray is cut (load is not copied), gray -> blur stays.
        Connection only = Assert.Single(fragment.Connections.Select(c =>
            new Connection(c.SourceNodeId, c.SourcePortId, c.TargetNodeId, c.TargetPortId)));
        Assert.Equal((gray, blur), (only.SourceNodeId, only.TargetNodeId));
    }

    [Fact]
    public void WithNewIds_RemapsIdsAndConnectionsAndShiftsPositions()
    {
        var (document, _, gray, blur) = Pipeline();
        GraphDocument fragment = GraphFragments.Extract(document, new HashSet<Guid> { gray, blur });

        GraphDocument copy = GraphFragments.WithNewIds(fragment, dx: 40, dy: -5);

        Assert.DoesNotContain(copy.Nodes, n => n.Id == gray || n.Id == blur);
        Assert.Equal([(140.0, 15.0), (240.0, 25.0)], copy.Nodes.Select(n => (n.X, n.Y)));
        ConnectionDocument connection = Assert.Single(copy.Connections);
        Assert.Equal((copy.Nodes[0].Id, copy.Nodes[1].Id), (connection.SourceNodeId, connection.TargetNodeId));
    }

    [Fact]
    public void PastingTwice_GivesIndependentWorkingNodes()
    {
        var (document, _, gray, blur) = Pipeline();
        GraphDocument fragment = GraphFragments.Extract(document, new HashSet<Guid> { gray, blur });

        // Two pastes of the same fragment must not clash (fresh ids each time) and must load
        // through the normal, validating loader - parameters included.
        Graph first = GraphSerializer.FromDocument(GraphFragments.WithNewIds(fragment, 0, 0), _registry, null).Graph;
        Graph second = GraphSerializer.FromDocument(GraphFragments.WithNewIds(fragment, 0, 0), _registry, null).Graph;

        Assert.Empty(first.Nodes.Select(n => n.Id).Intersect(second.Nodes.Select(n => n.Id)));
        Assert.Equal(3, ((GaussianBlurNode)second.Nodes.Single(n => n is GaussianBlurNode)).Sigma);
        Assert.Single(second.Connections);
    }

    [Fact]
    public void TopLeft_IsMinimumOfPositions()
    {
        var (document, _, gray, blur) = Pipeline();

        Assert.Equal((100.0, 20.0),
            GraphFragments.TopLeft(GraphFragments.Extract(document, new HashSet<Guid> { gray, blur })));
    }
}
