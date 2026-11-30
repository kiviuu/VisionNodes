using OpenCvSharp;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;
using VisionNodes.Core.Tests.Model;

namespace VisionNodes.Core.Tests.Evaluation;

public class GraphEvaluatorTests
{
    private readonly Graph _graph = new();

    // ---- test doubles for misbehaving nodes ----

    private sealed class FailingNode : Node
    {
        public FailingNode()
        {
            AddInput("in", "Image", PortType.Image);
            AddOutput("out", "Result", PortType.Image);
        }

        protected override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("bad parameter");
    }

    /// <summary>Registers an output Mat, then throws: the Mat must still be released.</summary>
    /// <remarks>
    /// The evaluator runs a SNAPSHOT copy of the node, so writing to a property of the node
    /// would change the copy, not the instance the test holds. A shared list works because
    /// MemberwiseClone copies the reference: original and copy point to the same list.
    /// (A nice demo of shallow copy - and why nodes must not keep per-run state in fields.)
    /// </remarks>
    private sealed class ThrowAfterCreateNode : Node
    {
        public ThrowAfterCreateNode() => AddOutput("out", "Result", PortType.Image);

        public List<Mat> Created { get; } = new();

        protected override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
        {
            Created.Add(outputs.CreateImage("out"));
            throw new InvalidOperationException("failed halfway");
        }
    }

    /// <summary>Declares GrayImage but outputs a 3-channel image.</summary>
    private sealed class WrongOutputTypeNode : Node
    {
        public WrongOutputTypeNode() => AddOutput("out", "Gray", PortType.GrayImage);

        protected override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken) =>
            outputs.SetImage("out", new Mat(2, 2, MatType.CV_8UC3, Scalar.All(0)));
    }

    /// <summary>Tries to output its borrowed input.</summary>
    private sealed class PassThroughNode : Node
    {
        public PassThroughNode()
        {
            AddInput("in", "Image", PortType.Image);
            AddOutput("out", "Result", PortType.Image);
        }

        protected override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken) =>
            outputs.SetImage("out", inputs.GetImage("in"));
    }

    private void Link(Node from, Node to, string toPort = "in") =>
        Assert.True(_graph.Connect(from.Id, "out", to.Id, toPort).IsSuccess);

    // ---- tests ----

    [Fact]
    public void Chain_ProducesExpectedPixels()
    {
        var src = _graph.AddNode(new ImageSourceNode());
        var invert = _graph.AddNode(new ImageFilterNode());
        Link(src, invert);

        using EvaluationCache result = GraphEvaluator.Evaluate(_graph);

        Assert.Equal(NodeStatus.Succeeded, result.GetOutcome(invert.Id)?.Status);
        Mat output = result.GetImage(invert.Id, "out")!;
        // BitwiseNot: 255 - value
        Assert.Equal(new Vec3b(245, 235, 225), output.At<Vec3b>(0, 0));
    }

    [Fact]
    public void FanOut_BothConsumersReadTheSameInput()
    {
        var src = _graph.AddNode(new ImageSourceNode());
        var a = _graph.AddNode(new ImageFilterNode());
        var b = _graph.AddNode(new ToGrayNode());
        Link(src, a);
        Link(src, b);

        using EvaluationCache result = GraphEvaluator.Evaluate(_graph);

        Assert.Equal(NodeStatus.Succeeded, result.GetOutcome(a.Id)?.Status);
        Assert.Equal(NodeStatus.Succeeded, result.GetOutcome(b.Id)?.Status);
        // The shared input was not modified by either consumer.
        Assert.Equal(new Vec3b(10, 20, 30), result.GetImage(src.Id, "out")!.At<Vec3b>(0, 0));
    }

    [Fact]
    public void UnconnectedInput_SkipsNode()
    {
        var lonely = _graph.AddNode(new ImageFilterNode());

        using EvaluationCache result = GraphEvaluator.Evaluate(_graph);

        Assert.Equal(NodeStatus.Skipped, result.GetOutcome(lonely.Id)?.Status);
        Assert.Null(result.GetImage(lonely.Id, "out"));
    }

    [Fact]
    public void FailingNode_IsFailed_DownstreamSkipped_IndependentBranchStillRuns()
    {
        var src = _graph.AddNode(new ImageSourceNode());
        var failing = _graph.AddNode(new FailingNode());
        var after = _graph.AddNode(new ImageFilterNode());
        var other = _graph.AddNode(new ImageFilterNode());
        Link(src, failing);
        Link(failing, after);
        Link(src, other);

        using EvaluationCache result = GraphEvaluator.Evaluate(_graph);

        Assert.Equal(new NodeOutcome(NodeStatus.Failed, "bad parameter"), result.GetOutcome(failing.Id));
        Assert.Equal(NodeStatus.Skipped, result.GetOutcome(after.Id)?.Status);
        Assert.Equal(NodeStatus.Succeeded, result.GetOutcome(other.Id)?.Status);
    }

    [Fact]
    public void OutputsOfFailedNode_AreDisposed()
    {
        var node = _graph.AddNode(new ThrowAfterCreateNode());

        using EvaluationCache result = GraphEvaluator.Evaluate(_graph);

        Assert.Equal(NodeStatus.Failed, result.GetOutcome(node.Id)?.Status);
        Assert.True(Assert.Single(node.Created).IsDisposed);
    }

    [Fact]
    public void WrongOutputType_IsReportedAsFailure()
    {
        var node = _graph.AddNode(new WrongOutputTypeNode());

        using EvaluationCache result = GraphEvaluator.Evaluate(_graph);

        NodeOutcome? outcome = result.GetOutcome(node.Id);
        Assert.Equal(NodeStatus.Failed, outcome?.Status);
        Assert.Contains("CV_8UC1", outcome?.Message);
    }

    [Fact]
    public void OutputtingAnInput_IsRejected()
    {
        var src = _graph.AddNode(new ImageSourceNode());
        var pass = _graph.AddNode(new PassThroughNode());
        Link(src, pass);

        using EvaluationCache result = GraphEvaluator.Evaluate(_graph);

        Assert.Equal(NodeStatus.Failed, result.GetOutcome(pass.Id)?.Status);
        // The source's image must survive: it is still owned by the result.
        Assert.False(result.GetImage(src.Id, "out")!.IsDisposed);
    }

    [Fact]
    public void Dispose_ReleasesAllImages()
    {
        var src = _graph.AddNode(new ImageSourceNode());
        var invert = _graph.AddNode(new ImageFilterNode());
        Link(src, invert);

        EvaluationCache result = GraphEvaluator.Evaluate(_graph);
        Mat a = result.GetImage(src.Id, "out")!;
        Mat b = result.GetImage(invert.Id, "out")!;
        result.Dispose();

        Assert.True(a.IsDisposed);
        Assert.True(b.IsDisposed);
    }

    [Fact]
    public void CancelledToken_Throws()
    {
        _graph.AddNode(new ImageSourceNode());
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.Throws<OperationCanceledException>(() => GraphEvaluator.Evaluate(_graph, cts.Token));
    }
}
