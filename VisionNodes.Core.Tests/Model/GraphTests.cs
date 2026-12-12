using VisionNodes.Core.Model;

namespace VisionNodes.Core.Tests.Model;

public class GraphTests
{
    private readonly Graph _graph = new();

    // ---- nodes ----

    [Fact]
    public void AddNode_ReturnsSameInstanceWithConcreteType()
    {
        var node = new ImageFilterNode();

        ImageFilterNode added = _graph.AddNode(node);

        Assert.Same(node, added);
        Assert.Same(node, _graph.FindNode(node.Id));
    }

    [Fact]
    public void AddNode_SameNodeTwice_Throws()
    {
        var node = _graph.AddNode(new ImageFilterNode());

        Assert.Throws<InvalidOperationException>(() => _graph.AddNode(node));
    }

    [Fact]
    public void RemoveNode_RemovesItsConnectionsAndReturnsThem()
    {
        var a = _graph.AddNode(new ImageSourceNode());
        var b = _graph.AddNode(new ImageFilterNode());
        var c = _graph.AddNode(new ImageFilterNode());
        _graph.Connect(a.Id, "out", b.Id, "in");
        _graph.Connect(b.Id, "out", c.Id, "in");

        var removed = _graph.RemoveNode(b.Id);

        Assert.Equal(2, removed.Count);
        Assert.Empty(_graph.Connections);
        Assert.Null(_graph.FindNode(b.Id));
        Assert.Equal([a, c], _graph.Nodes);
    }

    // ---- connections: happy paths ----

    [Fact]
    public void Connect_CompatiblePorts_Succeeds()
    {
        var a = _graph.AddNode(new ImageSourceNode());
        var b = _graph.AddNode(new ImageFilterNode());

        ConnectResult result = _graph.Connect(a.Id, "out", b.Id, "in");

        Assert.True(result.IsSuccess);
        Assert.Equal(new Connection(a.Id, "out", b.Id, "in"), Assert.Single(_graph.Connections));
        Assert.Equal(result.Connection, _graph.GetInputConnection(b.Id, "in"));
    }

    [Fact]
    public void Connect_OneOutputToManyInputs_IsAllowed()
    {
        var a = _graph.AddNode(new ImageSourceNode());
        var b = _graph.AddNode(new ImageFilterNode());
        var c = _graph.AddNode(new ImageFilterNode());

        Assert.True(_graph.Connect(a.Id, "out", b.Id, "in").IsSuccess);
        Assert.True(_graph.Connect(a.Id, "out", c.Id, "in").IsSuccess);
    }

    [Fact]
    public void Connect_MoreSpecificTypeIntoGeneralInput_Succeeds()
    {
        var src = _graph.AddNode(new ImageSourceNode());
        var gray = _graph.AddNode(new ToGrayNode());
        var blur = _graph.AddNode(new ImageFilterNode());
        _graph.Connect(src.Id, "out", gray.Id, "in");

        // GrayImage -> Image input
        Assert.True(_graph.Connect(gray.Id, "out", blur.Id, "in").IsSuccess);
    }

    [Fact]
    public void CanConnect_DoesNotChangeGraph()
    {
        var a = _graph.AddNode(new ImageSourceNode());
        var b = _graph.AddNode(new ImageFilterNode());

        Assert.True(_graph.CanConnect(a.Id, "out", b.Id, "in").IsSuccess);
        Assert.Empty(_graph.Connections);
    }

    [Fact]
    public void Disconnect_WithEqualRecord_RemovesConnection()
    {
        var a = _graph.AddNode(new ImageSourceNode());
        var b = _graph.AddNode(new ImageFilterNode());
        _graph.Connect(a.Id, "out", b.Id, "in");

        // A new, equal connection (not the stored instance) is enough.
        Assert.True(_graph.Disconnect(new Connection(a.Id, "out", b.Id, "in")));
        Assert.False(_graph.Disconnect(new Connection(a.Id, "out", b.Id, "in")));
    }

    // ---- connections: rejected ----

    [Fact]
    public void Connect_GrayIntoMaskInput_IsRejectedAndGraphUnchanged()
    {
        var src = _graph.AddNode(new ImageSourceNode());
        var gray = _graph.AddNode(new ToGrayNode());
        var erode = _graph.AddNode(new MaskFilterNode());
        _graph.Connect(src.Id, "out", gray.Id, "in");

        ConnectResult result = _graph.Connect(gray.Id, "out", erode.Id, "in");

        Assert.Equal(ConnectionError.IncompatibleTypes, result.Error);
        Assert.NotNull(result.Message);
        Assert.Null(result.Connection);
        Assert.Single(_graph.Connections);
    }

    [Fact]
    public void Connect_UnknownPorts_AreRejected()
    {
        var a = _graph.AddNode(new ImageSourceNode());
        var b = _graph.AddNode(new ImageFilterNode());

        Assert.Equal(ConnectionError.SourcePortNotFound, _graph.Connect(a.Id, "nope", b.Id, "in").Error);
        Assert.Equal(ConnectionError.TargetPortNotFound, _graph.Connect(a.Id, "out", b.Id, "nope").Error);
        // Direction matters: "out" of b is an output, it cannot be a target.
        Assert.Equal(ConnectionError.TargetPortNotFound, _graph.Connect(a.Id, "out", b.Id, "out").Error);
    }

    [Fact]
    public void Connect_NodeToItself_IsRejected()
    {
        var b = _graph.AddNode(new ImageFilterNode());

        Assert.Equal(ConnectionError.SameNode, _graph.Connect(b.Id, "out", b.Id, "in").Error);
    }

    [Fact]
    public void Connect_SameConnectionTwice_IsRejected()
    {
        var a = _graph.AddNode(new ImageSourceNode());
        var b = _graph.AddNode(new ImageFilterNode());
        _graph.Connect(a.Id, "out", b.Id, "in");

        // Even with replaceExisting: replacing a wire with itself is pointless.
        Assert.Equal(ConnectionError.AlreadyExists,
            _graph.Connect(a.Id, "out", b.Id, "in", replaceExisting: true).Error);
    }

    [Fact]
    public void Connect_OccupiedInput_IsRejectedByDefault()
    {
        var a1 = _graph.AddNode(new ImageSourceNode());
        var a2 = _graph.AddNode(new ImageSourceNode());
        var b = _graph.AddNode(new ImageFilterNode());
        _graph.Connect(a1.Id, "out", b.Id, "in");

        ConnectResult result = _graph.Connect(a2.Id, "out", b.Id, "in");

        Assert.Equal(ConnectionError.TargetAlreadyConnected, result.Error);
        Assert.Equal(a1.Id, Assert.Single(_graph.Connections).SourceNodeId);
    }

    [Fact]
    public void Connect_OccupiedInputWithReplace_ReplacesAndReportsOldConnection()
    {
        var a1 = _graph.AddNode(new ImageSourceNode());
        var a2 = _graph.AddNode(new ImageSourceNode());
        var b = _graph.AddNode(new ImageFilterNode());
        _graph.Connect(a1.Id, "out", b.Id, "in");

        ConnectResult result = _graph.Connect(a2.Id, "out", b.Id, "in", replaceExisting: true);

        Assert.True(result.IsSuccess);
        Assert.Equal(new Connection(a1.Id, "out", b.Id, "in"), result.Replaced);
        Assert.Equal(a2.Id, Assert.Single(_graph.Connections).SourceNodeId);
    }

    [Fact]
    public void Connect_ClosingACycle_IsRejected()
    {
        // a -> b -> c, then try c -> a
        var a = _graph.AddNode(new ImageFilterNode());
        var b = _graph.AddNode(new ImageFilterNode());
        var c = _graph.AddNode(new ImageFilterNode());
        _graph.Connect(a.Id, "out", b.Id, "in");
        _graph.Connect(b.Id, "out", c.Id, "in");

        ConnectResult result = _graph.Connect(c.Id, "out", a.Id, "in");

        Assert.Equal(ConnectionError.WouldCreateCycle, result.Error);
        Assert.Equal(2, _graph.Connections.Count);
    }

    // ---- programmer errors ----

    [Fact]
    public void Connect_NodeFromOutsideGraph_Throws()
    {
        var inGraph = _graph.AddNode(new ImageSourceNode());
        var outside = new ImageFilterNode();

        Assert.Throws<ArgumentException>(() => _graph.Connect(inGraph.Id, "out", outside.Id, "in"));
    }

    [Fact]
    public void RemoveNode_Unknown_Throws()
    {
        Assert.Throws<ArgumentException>(() => _graph.RemoveNode(Guid.NewGuid()));
    }
}
