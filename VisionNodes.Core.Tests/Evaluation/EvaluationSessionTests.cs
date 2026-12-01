using OpenCvSharp;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;
using VisionNodes.Core.Tests.Model;

namespace VisionNodes.Core.Tests.Evaluation;

// IAsyncLifetime = async setup/teardown in xUnit (needed because the session disposes asynchronously).
public sealed class EvaluationSessionTests : IAsyncLifetime
{
    // Safety net: an async test that deadlocks should fail, not hang the whole test run.
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private readonly Graph _graph = new();
    private readonly EvaluationSession _session = new(thumbnailSize: 64);

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await _session.DisposeAsync();

    // ---- test doubles ----

    /// <summary>Produces a large (1000 x 500) gray image, to see thumbnails being scaled.</summary>
    private sealed class BigImageNode : Node
    {
        public BigImageNode() => AddOutput("out", "Image", PortType.GrayImage);

        protected override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken) =>
            outputs.SetImage("out", new Mat(500, 1000, MatType.CV_8UC1, Scalar.All(100)));
    }

    /// <summary>Label map with vertical stripes of labels 0 and 5, every 2 pixels.</summary>
    private sealed class StripedLabelsNode : Node
    {
        public StripedLabelsNode() => AddOutput("out", "Labels", PortType.Labels);

        protected override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
        {
            var labels = new Mat(200, 200, MatType.CV_32SC1, Scalar.All(0));
            for (int x = 0; x < 200; x += 4)
            {
                // ColRange returns a NEW Mat header (a view sharing the pixels of "labels").
                // The header itself is a native object and must be disposed too.
                using Mat stripe = labels.ColRange(x, x + 2);
                stripe.SetTo(Scalar.All(5));
            }
            outputs.SetImage("out", labels);
        }
    }

    /// <summary>Outputs the mean intensity of its input as a Number.</summary>
    private sealed class MeanNode : Node
    {
        public MeanNode()
        {
            AddInput("in", "Image", PortType.Image);
            AddOutput("mean", "Mean", PortType.Number);
        }

        protected override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken) =>
            outputs.SetNumber("mean", Cv2.Mean(inputs.GetImage("in")).Val0);
    }

    /// <summary>
    /// Signals that it started, then blocks until released or cancelled.
    /// The events are shared with snapshot copies because MemberwiseClone copies references.
    /// </summary>
    private sealed class BlockingNode : Node
    {
        public ManualResetEventSlim Started { get; } = new();
        public ManualResetEventSlim Release { get; } = new();

        public BlockingNode()
        {
            AddInput("in", "Image", PortType.Image);
            AddOutput("out", "Result", PortType.Image);
        }

        protected override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
        {
            Started.Set();
            Release.Wait(cancellationToken); // throws OperationCanceledException when cancelled
            inputs.GetImage("in").CopyTo(outputs.CreateImage("out"));
        }
    }

    /// <summary>Evaluates with no competing requests, so a report must come back.</summary>
    private async Task<EvaluationReport> RunAsync(OutputRef? output = null)
    {
        EvaluationReport? report = await _session.EvaluateAsync(_graph, output).WaitAsync(Timeout);
        Assert.NotNull(report);
        return report;
    }

    // ---- tests ----

    [Fact]
    public async Task Report_ContainsOutcomesThumbnailsAndNumbers()
    {
        var big = _graph.AddNode(new BigImageNode());
        var mean = _graph.AddNode(new MeanNode());
        _graph.Connect(big.Id, "out", mean.Id, "in");

        using EvaluationReport report = await RunAsync();

        Assert.Equal(NodeStatus.Succeeded, report.GetOutcome(mean.Id)?.Status);
        Assert.Equal(100, report.GetNumber(mean.Id, "mean"));

        Mat thumbnail = report.GetThumbnail(big.Id, "out")!;
        Assert.Equal(new Size(64, 32), thumbnail.Size()); // longer side 64, aspect ratio kept
        Assert.Null(report.GetFullResolution(new OutputRef(big.Id, "out"))); // not requested
    }

    [Fact]
    public async Task FullResolution_IsAnIndependentCopy()
    {
        var big = _graph.AddNode(new BigImageNode());
        var output = new OutputRef(big.Id, "out");

        EvaluationReport first = await RunAsync(output);
        Mat full = first.GetFullResolution(output)!;
        Assert.Equal(new Size(1000, 500), full.Size());

        // Force recomputation: the cache replaces (disposes) its Mat...
        big.Invalidate();
        using EvaluationReport second = await RunAsync(output);

        // ...but the first report's copy is untouched.
        Assert.False(full.IsDisposed);
        first.Dispose();
        Assert.True(full.IsDisposed);
    }

    [Fact]
    public async Task TakeFullResolution_MovesOwnershipToTheCaller()
    {
        var big = _graph.AddNode(new BigImageNode());

        var output = new OutputRef(big.Id, "out");

        Mat taken;
        using (EvaluationReport report = await RunAsync(output))
        {
            taken = report.TakeFullResolution(output)!;
            Assert.Null(report.GetFullResolution(output));  // the report no longer has it...
            Assert.Null(report.TakeFullResolution(output)); // ...so it cannot be taken twice
        }

        using (taken)
        {
            Assert.False(taken.IsDisposed); // disposing the report did not touch it
            Assert.Equal(new Size(1000, 500), taken.Size());
        }
    }

    [Fact]
    public async Task SeveralOutputs_CanBeRequestedInFullResolution()
    {
        var big = _graph.AddNode(new BigImageNode());
        var labels = _graph.AddNode(new StripedLabelsNode());
        var image = new OutputRef(big.Id, "out");
        var labelMap = new OutputRef(labels.Id, "out");

        EvaluationReport? report = await _session.EvaluateAsync(_graph, [image, labelMap]).WaitAsync(Timeout);
        Assert.NotNull(report);

        Mat taken;
        using (report)
        {
            Assert.Equal(new Size(1000, 500), report.GetFullResolution(image)!.Size());
            taken = report.TakeFullResolution(labelMap)!; // taking one leaves the other in the report
            Assert.NotNull(report.GetFullResolution(image));
        }
        using (taken)
        {
            Assert.Equal(MatType.CV_32SC1, taken.Type());
            Assert.False(taken.IsDisposed);
        }
    }

    [Fact]
    public async Task LabelThumbnails_UseNearestNeighbour()
    {
        var labels = _graph.AddNode(new StripedLabelsNode());

        using EvaluationReport report = await RunAsync();

        Mat thumbnail = report.GetThumbnail(labels.Id, "out")!;
        Assert.Equal(MatType.CV_32SC1, thumbnail.Type());
        // Averaging would create values between 0 and 5 (objects that do not exist).
        int width = thumbnail.Width; // every Mat.Width read is a call into native code
        for (int x = 0; x < width; x++)
        {
            Assert.Contains(thumbnail.At<int>(0, x), new[] { 0, 5 });
        }
    }

    [Fact]
    public async Task NewRequest_CancelsThePreviousOne()
    {
        var source = _graph.AddNode(new ImageSourceNode());
        var blocking = _graph.AddNode(new BlockingNode());
        _graph.Connect(source.Id, "out", blocking.Id, "in");

        Task<EvaluationReport?> first = _session.EvaluateAsync(_graph);
        Assert.True(blocking.Started.Wait(Timeout), "first evaluation did not start");

        Task<EvaluationReport?> second = _session.EvaluateAsync(_graph);

        // The first request is abandoned while still blocked inside the node:
        // no exception, just "no report for you".
        Assert.Null(await first.WaitAsync(Timeout));

        blocking.Release.Set();
        using EvaluationReport? report = await second.WaitAsync(Timeout);
        Assert.Equal(NodeStatus.Succeeded, report?.GetOutcome(blocking.Id)?.Status);
    }

    [Fact]
    public async Task RequestWaitingInQueue_IsSkippedWhenReplaced()
    {
        var source = _graph.AddNode(new ImageSourceNode());
        var blocking = _graph.AddNode(new BlockingNode());
        _graph.Connect(source.Id, "out", blocking.Id, "in");

        Task<EvaluationReport?> first = _session.EvaluateAsync(_graph);
        Assert.True(blocking.Started.Wait(Timeout), "first evaluation did not start");

        // second waits for the lock held by first; third replaces BOTH of them.
        Task<EvaluationReport?> second = _session.EvaluateAsync(_graph);
        Task<EvaluationReport?> third = _session.EvaluateAsync(_graph);

        Assert.Null(await first.WaitAsync(Timeout));
        Assert.Null(await second.WaitAsync(Timeout)); // never ran: cancelled while waiting

        blocking.Release.Set();
        using EvaluationReport? report = await third.WaitAsync(Timeout);
        Assert.NotNull(report);
    }

    [Fact]
    public async Task CallerToken_CancelsRequest()
    {
        _graph.AddNode(new ImageSourceNode());
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => _session.EvaluateAsync(_graph, cancellationToken: cts.Token).WaitAsync(Timeout));
    }

    [Fact]
    public async Task SecondRequestWithoutChanges_ReusesCache()
    {
        _graph.AddNode(new BigImageNode());

        using EvaluationReport first = await RunAsync();
        using EvaluationReport second = await RunAsync();

        Assert.Equal(new EvaluationStats(Computed: 1, Reused: 0), first.Stats);
        Assert.Equal(new EvaluationStats(Computed: 0, Reused: 1), second.Stats);
    }

    [Fact]
    public async Task AfterDispose_NewRequestsThrow_ButOldReportsStayValid()
    {
        var big = _graph.AddNode(new BigImageNode());
        using EvaluationReport report = await RunAsync();

        await _session.DisposeAsync();

        Assert.False(report.GetThumbnail(big.Id, "out")!.IsDisposed);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => _session.EvaluateAsync(_graph));
    }
}
