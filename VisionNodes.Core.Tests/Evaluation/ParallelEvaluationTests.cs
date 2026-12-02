using OpenCvSharp;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.Arithmetic;
using VisionNodes.Core.Nodes.Conversion;
using VisionNodes.Core.Nodes.Filters;
using VisionNodes.Core.Nodes.Thresholding;
using VisionNodes.Core.Tests.Model;

namespace VisionNodes.Core.Tests.Evaluation;

/// <summary>Independent branches computed at the same time (GraphEvaluator with maxParallelism &gt; 1).</summary>
public class ParallelEvaluationTests
{
    /// <summary>Copies its input after a pause - long enough to see two of them overlap. Counts who is running.</summary>
    private sealed class SlowNode : Node
    {
        private static int s_running;

        public SlowNode(int milliseconds = 150)
        {
            Milliseconds = milliseconds;
            AddInput("in", "Image", PortType.Image);
            AddOutput("out", "Image", PortType.Image);
        }

        public int Milliseconds { get; }

        /// <summary>How many SlowNodes are inside Evaluate right now (all instances, all threads).</summary>
        public static int Running => Volatile.Read(ref s_running);

        protected override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref s_running);
            try
            {
                Thread.Sleep(Milliseconds);
                inputs.GetImage("in").CopyTo(outputs.CreateImage("out"));
            }
            finally
            {
                Interlocked.Decrement(ref s_running);
            }
        }
    }

    /// <summary>
    /// Waits inside Evaluate until every node sharing its <see cref="CountdownEvent"/> has arrived there too. Two of
    /// them can only both get through when they run AT THE SAME TIME - one after another, the first one waits in vain.
    /// </summary>
    /// <remarks>
    /// Proof by meeting, not by the clock: a test that compares start and end times fails on a busy machine (a CI
    /// runner with 3 cores running other tests) whenever the thread pool is slow to hand out the second thread. A
    /// meeting only needs the two to overlap at SOME point - the generous timeout covers any delay of the pool.
    /// </remarks>
    private sealed class MeetingNode : Node
    {
        private readonly CountdownEvent _meeting;
        private readonly int[] _met; // shared with the evaluator's copies of the node (MemberwiseClone keeps references)

        public MeetingNode(CountdownEvent meeting, int[] met)
        {
            _meeting = meeting;
            _met = met;
            AddInput("in", "Image", PortType.Image);
            AddOutput("out", "Image", PortType.Image);
        }

        protected override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
        {
            _meeting.Signal();
            if (_meeting.Wait(TimeSpan.FromSeconds(20), cancellationToken))
            {
                Interlocked.Increment(ref _met[0]);
            }
            inputs.GetImage("in").CopyTo(outputs.CreateImage("out"));
        }
    }

    /// <summary>
    /// Cancels the run itself, from inside Evaluate, then still takes a moment - like a user pressing "cancel" while
    /// a node is computing. Deterministic, unlike a CancellationTokenSource timer: the timer's callback runs on the
    /// thread pool, and on a busy CI runner (2 cores, Thread.Sleep blocking pool threads) it fired only after the
    /// whole run had finished - the test then saw no cancellation at all.
    /// </summary>
    private sealed class CancellingNode : Node
    {
        private readonly CancellationTokenSource _cancel;

        public CancellingNode(CancellationTokenSource cancel)
        {
            _cancel = cancel;
            AddInput("in", "Image", PortType.Image);
            AddOutput("out", "Image", PortType.Image);
        }

        protected override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
        {
            _cancel.Cancel();
            Thread.Sleep(50);
            inputs.GetImage("in").CopyTo(outputs.CreateImage("out"));
        }
    }

    private sealed class ThrowingNode : Node
    {
        public ThrowingNode()
        {
            AddInput("in", "Image", PortType.Image);
            AddOutput("out", "Image", PortType.Image);
        }

        protected override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("boom");
    }

    private static void Connect(Graph graph, Node from, string output, Node to, string input) =>
        Assert.True(graph.Connect(from.Id, output, to.Id, input).IsSuccess);

    [Fact]
    public async Task IndependentBranches_RunAtTheSameTime()
    {
        var graph = new Graph();
        var source = graph.AddNode(new ImageSourceNode());
        using var meeting = new CountdownEvent(2);
        int[] met = [0];
        var a = graph.AddNode(new MeetingNode(meeting, met));
        var b = graph.AddNode(new MeetingNode(meeting, met));
        Connect(graph, source, "out", a, "in");
        Connect(graph, source, "out", b, "in");
        await using var session = new EvaluationSession(thumbnailSize: 16) { MaxParallelism = 2 };

        using EvaluationReport? report = await session.EvaluateAsync(graph);

        // Both got through the meeting: they were inside Evaluate at the same time.
        Assert.Equal(2, met[0]);
        NodeTiming ta = report!.Timings.Single(t => t.NodeId == a.Id), tb = report.Timings.Single(t => t.NodeId == b.Id);
        Assert.NotEqual(ta.ThreadId, tb.ThreadId);
        Assert.Equal(2, report.MaxParallelism);
    }

    [Fact]
    public async Task ANode_StartsOnlyAfterItsInputsFinished()
    {
        var graph = new Graph();
        var source = graph.AddNode(new ImageSourceNode());
        var first = graph.AddNode(new SlowNode(60));
        var second = graph.AddNode(new SlowNode(10));
        Connect(graph, source, "out", first, "in");
        Connect(graph, first, "out", second, "in");
        await using var session = new EvaluationSession(thumbnailSize: 16) { MaxParallelism = 4 };

        using EvaluationReport? report = await session.EvaluateAsync(graph);

        NodeTiming t1 = report!.Timings.Single(t => t.NodeId == first.Id), t2 = report.Timings.Single(t => t.NodeId == second.Id);
        Assert.True(t2.Start >= t1.Start + t1.Duration);
    }

    [Fact]
    public void ParallelRun_ComputesExactlyWhatTheSequentialOneComputes()
    {
        // A diamond with real nodes: source -> gray -> (blur, median) -> combine -> Otsu.
        Graph Build()
        {
            var graph = new Graph();
            var source = graph.AddNode(new ImageSourceNode());
            var gray = graph.AddNode(new GrayscaleNode());
            var blur = graph.AddNode(new GaussianBlurNode { Sigma = 2 });
            var median = graph.AddNode(new MedianBlurNode());
            var combine = graph.AddNode(new ArithmeticNode());
            var otsu = graph.AddNode(new OtsuThresholdNode());
            Connect(graph, source, "out", gray, GrayscaleNode.InputPort);
            Connect(graph, gray, GrayscaleNode.OutputPort, blur, GaussianBlurNode.InputPort);
            Connect(graph, gray, GrayscaleNode.OutputPort, median, MedianBlurNode.InputPort);
            Connect(graph, blur, GaussianBlurNode.OutputPort, combine, combine.Inputs[0].Id);
            Connect(graph, median, MedianBlurNode.OutputPort, combine, combine.Inputs[1].Id);
            Connect(graph, combine, combine.Outputs[0].Id, otsu, ThresholdNodeBase.InputPort);
            return graph;
        }
        Graph graph = Build();
        GraphSnapshot snapshot = graph.CreateSnapshot();
        using var sequential = new EvaluationCache();
        using var parallel = new EvaluationCache();

        EvaluationStats one = GraphEvaluator.Evaluate(snapshot, sequential, maxParallelism: 1);
        EvaluationStats many = GraphEvaluator.Evaluate(snapshot, parallel, maxParallelism: 4);

        Assert.Equal(one, many);
        foreach (Node node in graph.Nodes)
        {
            Assert.Equal(NodeStatus.Succeeded, parallel.GetOutcome(node.Id)!.Status);
            foreach (PortDefinition port in node.Outputs)
            {
                // Numbers (Otsu's threshold) compared as numbers: a null Mat passed to OpenCV would crash the
                // whole test process in native code instead of failing the test.
                if (port.Type == PortType.Number)
                {
                    Assert.Equal(sequential.GetNumber(node.Id, port.Id), parallel.GetNumber(node.Id, port.Id));
                    continue;
                }
                Mat? expected = sequential.GetImage(node.Id, port.Id), actual = parallel.GetImage(node.Id, port.Id);
                Assert.NotNull(expected);
                Assert.NotNull(actual);
                Assert.Equal(0, Cv2.Norm(expected, actual, NormTypes.L1));
            }
        }
        // And a second run reuses everything, in parallel too.
        Assert.Equal(new EvaluationStats(0, 6), GraphEvaluator.Evaluate(snapshot, parallel, maxParallelism: 4));
    }

    [Fact]
    public void FailureInOneBranch_DoesNotStopTheOther()
    {
        var graph = new Graph();
        var source = graph.AddNode(new ImageSourceNode());
        var broken = graph.AddNode(new ThrowingNode());
        var fine = graph.AddNode(new SlowNode(20));
        Connect(graph, source, "out", broken, "in");
        Connect(graph, source, "out", fine, "in");
        using var cache = new EvaluationCache();

        GraphEvaluator.Evaluate(graph.CreateSnapshot(), cache, maxParallelism: 2);

        Assert.Equal(NodeStatus.Failed, cache.GetOutcome(broken.Id)!.Status);
        Assert.Equal(NodeStatus.Succeeded, cache.GetOutcome(fine.Id)!.Status);
    }

    [Fact]
    public void Cancellation_StopsTheRun_AndNoNodeIsStillRunningAfterwards()
    {
        using var cts = new CancellationTokenSource();
        var graph = new Graph();
        var source = graph.AddNode(new ImageSourceNode());
        var a = graph.AddNode(new CancellingNode(cts)); // cancels while b is (probably) still computing
        var b = graph.AddNode(new SlowNode(200));
        var after = graph.AddNode(new SlowNode(200));
        Connect(graph, source, "out", a, "in");
        Connect(graph, source, "out", b, "in");
        Connect(graph, a, "out", after, "in");
        using var cache = new EvaluationCache();

        Assert.ThrowsAny<OperationCanceledException>(
            () => GraphEvaluator.Evaluate(graph.CreateSnapshot(), cache, cts.Token, maxParallelism: 2));

        // Evaluate waited for the nodes that were running: nothing touches the cache any more...
        Assert.Equal(0, SlowNode.Running);
        // ...and the node after the cancellation point never started.
        Assert.Null(cache.GetOutcome(after.Id));
    }
}
