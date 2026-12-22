using OpenCvSharp;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.IO;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.IO;
using VisionNodes.Core.Registry;
using VisionNodes.Core.Tests.Model;

namespace VisionNodes.Core.Tests.Evaluation;

public sealed class IncrementalEvaluationTests : IDisposable
{
    private readonly Graph _graph = new();
    private readonly EvaluationCache _cache = new();

    public void Dispose() => _cache.Dispose();

    /// <summary>Adds a constant to every pixel. Has one parameter, declared the "proper" way.</summary>
    private sealed class AddConstantNode : Node
    {
        public AddConstantNode()
        {
            AddInput("in", "Image", PortType.Image);
            AddOutput("out", "Result", PortType.Image);
        }

        public double Amount
        {
            get => _amount;
            set => SetParameter(ref _amount, value);
        }
        private double _amount = 1;

        protected override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken) =>
            Cv2.Add(inputs.GetImage("in"), Scalar.All(Amount), outputs.CreateImage("out"));
    }

    /// <summary>Takes at least 30 ms, so its measured time is clearly above zero.</summary>
    private sealed class SlowNode : Node
    {
        public SlowNode()
        {
            AddInput("in", "Image", PortType.Image);
            AddOutput("out", "Result", PortType.Image);
        }

        protected override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
        {
            Thread.Sleep(30);
            inputs.GetImage("in").CopyTo(outputs.CreateImage("out"));
        }
    }

    private EvaluationStats Run() => GraphEvaluator.Evaluate(_graph.CreateSnapshot(), _cache);

    private void Link(Node from, Node to, string toPort = "in") =>
        Assert.True(_graph.Connect(from.Id, "out", to.Id, toPort).IsSuccess);

    /// <summary>source -> a -> b</summary>
    private (ImageSourceNode Source, AddConstantNode A, AddConstantNode B) BuildChain()
    {
        var source = _graph.AddNode(new ImageSourceNode());
        var a = _graph.AddNode(new AddConstantNode());
        var b = _graph.AddNode(new AddConstantNode());
        Link(source, a);
        Link(a, b);
        return (source, a, b);
    }

    /// <summary>The image saved again by another program: no parameter changed, yet the result must.</summary>
    [Fact]
    public void AFileChangedOnDisk_IsReadAgain_AnUnchangedOneIsNot()
    {
        string folder = Directory.CreateTempSubdirectory("visionnodes-files-").FullName;
        try
        {
            string file = Path.Combine(folder, "a.png");
            void Save(int size)
            {
                using var image = new Mat(size, size, MatType.CV_8UC1, Scalar.All(7));
                ImageFile.Save(image, file);
            }
            Save(10);
            var load = _graph.AddNode(new LoadImageNode { FilePath = file });
            var preview = _graph.AddNode(new ImageFolderNode { Folder = folder });
            var add = _graph.AddNode(new AddConstantNode());
            Link(load, add);

            Assert.Equal(new EvaluationStats(3, 0), Run());
            Assert.Equal(new EvaluationStats(0, 3), Run());

            Save(20);
            Assert.Equal(new EvaluationStats(3, 0), Run());
            Assert.Equal(20, _cache.GetImage(add.Id, "out")!.Rows);

            File.Delete(file);
            Run();
            Assert.Equal(NodeStatus.Failed, _cache.GetOutcome(load.Id)!.Status);
            Assert.Equal(NodeStatus.Failed, _cache.GetOutcome(preview.Id)!.Status);
            Assert.Equal(new EvaluationStats(0, 3), Run()); // still missing: not tried again and again

            Save(30); // it is back: the error goes away by itself
            Run();
            Assert.Equal(30, _cache.GetImage(preview.Id, "out")!.Rows);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void EveryNodeWithAFileParameter_TellsWhenTheFileChanged()
    {
        List<NodeDescriptor> readers = NodeRegistry.CreateDefault().Nodes
            .Where(d => d.Parameters.Any(p => p.Kind == ParamKind.FilePath)).ToList();

        Assert.Contains(readers, d => d.NodeType == typeof(LoadImageNode)); // the search itself finds them
        Assert.Empty(readers.Where(d => !typeof(IFileSource).IsAssignableFrom(d.NodeType)).Select(d => d.TypeId));
    }

    [Fact]
    public void Duration_IsMeasured_KeptWhenReused_AndMissingForSkippedNodes()
    {
        var source = _graph.AddNode(new ImageSourceNode());
        var slow = _graph.AddNode(new SlowNode());
        var unconnected = _graph.AddNode(new AddConstantNode()); // its input is free: skipped
        Link(source, slow);

        Run();
        TimeSpan measured = _cache.GetDuration(slow.Id)!.Value;
        Run(); // nothing changed: reused, not computed again

        Assert.True(measured >= TimeSpan.FromMilliseconds(25), measured.ToString());
        Assert.Equal(measured, _cache.GetDuration(slow.Id)); // the cost of the node, not of this run
        Assert.Null(_cache.GetDuration(unconnected.Id));
    }

    [Fact]
    public void SecondRunWithoutChanges_ReusesEverything()
    {
        var (_, _, b) = BuildChain();
        Assert.Equal(new EvaluationStats(Computed: 3, Reused: 0), Run());
        Mat first = _cache.GetImage(b.Id, "out")!;

        Assert.Equal(new EvaluationStats(Computed: 0, Reused: 3), Run());
        Assert.Same(first, _cache.GetImage(b.Id, "out")); // literally the same object
    }

    [Fact]
    public void ParameterChange_RecomputesNodeAndDownstreamOnly()
    {
        var (source, a, b) = BuildChain();
        Run();
        Mat sourceImage = _cache.GetImage(source.Id, "out")!;
        Mat oldA = _cache.GetImage(a.Id, "out")!;

        a.Amount = 5;
        EvaluationStats stats = Run();

        Assert.Equal(new EvaluationStats(Computed: 2, Reused: 1), stats);
        Assert.Same(sourceImage, _cache.GetImage(source.Id, "out")); // upstream untouched
        Assert.True(oldA.IsDisposed);                                // replaced result released
        // source pixel B channel = 10, a adds 5, b adds 1
        Assert.Equal(16, _cache.GetImage(b.Id, "out")!.At<Vec3b>(0, 0).Item0);
    }

    [Fact]
    public void SettingSameValue_DoesNotInvalidate()
    {
        var (_, a, _) = BuildChain();
        Run();
        long version = a.Version;

        a.Amount = a.Amount;

        Assert.Equal(version, a.Version);
        Assert.Equal(0, Run().Computed);
    }

    [Fact]
    public void Invalidate_ForcesRecompute()
    {
        var (source, _, _) = BuildChain();
        Run();

        source.Invalidate();

        Assert.Equal(3, Run().Computed);
    }

    [Fact]
    public void Rewiring_RecomputesAffectedNodes()
    {
        var (source, a, b) = BuildChain();
        Run();

        // b now reads straight from source instead of from a.
        Assert.True(_graph.Connect(source.Id, "out", b.Id, "in", replaceExisting: true).IsSuccess);
        EvaluationStats stats = Run();

        Assert.Equal(new EvaluationStats(Computed: 1, Reused: 2), stats);
        Assert.Equal(11, _cache.GetImage(b.Id, "out")!.At<Vec3b>(0, 0).Item0);
    }

    [Fact]
    public void Disconnecting_SkipsNodeAndReleasesItsOldResult()
    {
        var (_, a, b) = BuildChain();
        Run();
        Mat oldB = _cache.GetImage(b.Id, "out")!;

        _graph.Disconnect(new Connection(a.Id, "out", b.Id, "in"));
        Run();

        Assert.Equal(NodeStatus.Skipped, _cache.GetOutcome(b.Id)?.Status);
        Assert.Null(_cache.GetImage(b.Id, "out"));
        Assert.True(oldB.IsDisposed);
    }

    [Fact]
    public void RemovedNode_IsDroppedFromCache()
    {
        var (_, _, b) = BuildChain();
        Run();
        Mat oldB = _cache.GetImage(b.Id, "out")!;

        _graph.RemoveNode(b.Id);
        Run();

        Assert.Null(_cache.GetOutcome(b.Id));
        Assert.True(oldB.IsDisposed);
    }

    [Fact]
    public void Snapshot_IsNotAffectedByLaterEdits()
    {
        var (_, a, _) = BuildChain();
        GraphSnapshot snapshot = _graph.CreateSnapshot();

        a.Amount = 100;
        _graph.RemoveNode(a.Id);

        var snapshotA = (AddConstantNode)snapshot.Nodes.Single(n => n.Id == a.Id);
        Assert.Equal(1, snapshotA.Amount);   // the copy kept the old parameter
        Assert.Equal(2, snapshot.Connections.Count);
    }

    [Fact]
    public void CancelledRun_LeavesCacheUsable()
    {
        var (_, a, b) = BuildChain();
        Run();
        a.Amount = 5;
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.Throws<OperationCanceledException>(
            () => GraphEvaluator.Evaluate(_graph.CreateSnapshot(), _cache, cts.Token));

        // Old results are still valid objects, and the next run catches up.
        Assert.False(_cache.GetImage(b.Id, "out")!.IsDisposed);
        Assert.Equal(new EvaluationStats(Computed: 2, Reused: 1), Run());
    }
}
