using System.Text.Json;
using OpenCvSharp;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.Arithmetic;
using VisionNodes.Core.Nodes.Conversion;
using VisionNodes.Core.Nodes.Filters;
using VisionNodes.Core.Nodes.Segmentation;
using VisionNodes.Core.Nodes.Thresholding;
using VisionNodes.Core.Registry;
using VisionNodes.Core.Serialization;

namespace VisionNodes.Core.Tests.Model;

public class BypassTests
{
    // ---- which input an output passes on ----

    [Fact]
    public void Output_PassesTheInputItFollows()
    {
        var blur = new GaussianBlurNode();

        Assert.Equal(GaussianBlurNode.InputPort, blur.GetBypassInput(blur.Outputs[0])!.Id);
    }

    [Fact]
    public void ImageOutput_PassesAnImageInput_EvenOfAnotherImageType()
    {
        // Grayscale: Image in, GrayImage out - both images, so the colour image comes out.
        var gray = new GrayscaleNode();

        Assert.Equal(GrayscaleNode.InputPort, gray.GetBypassInput(gray.Outputs[0])!.Id);
    }

    [Fact]
    public void Outputs_OfAnotherKind_PassNothing()
    {
        // Connected components: mask in, Labels + Number out - neither has a matching input.
        var components = new ConnectedComponentsNode();

        Assert.All(components.Outputs, output => Assert.Null(components.GetBypassInput(output)));
    }

    // ---- types ----

    [Fact]
    public void BypassedNode_GivesTheTypeThatComesIn()
    {
        var graph = new Graph();
        var source = graph.AddNode(new ImageSourceNode());
        var gray = graph.AddNode(new GrayscaleNode());
        Connect(graph, source, "out", gray, GrayscaleNode.InputPort);

        Assert.True(graph.TrySetBypassed(gray.Id, true, out _));

        Assert.Equal(PortType.Image, graph.GetOutputType(gray.Id, GrayscaleNode.OutputPort));
    }

    [Fact]
    public void Bypass_ThatWouldBreakAWireDownstream_IsRejected()
    {
        // Colour -> Grayscale -> Otsu: bypassed, Grayscale would pass COLOUR into Otsu, which needs gray.
        var graph = new Graph();
        var source = graph.AddNode(new ImageSourceNode());
        var gray = graph.AddNode(new GrayscaleNode());
        var otsu = graph.AddNode(new OtsuThresholdNode());
        Connect(graph, source, "out", gray, GrayscaleNode.InputPort);
        Connect(graph, gray, GrayscaleNode.OutputPort, otsu, ThresholdNodeBase.InputPort);
        long version = gray.Version;

        bool done = graph.TrySetBypassed(gray.Id, true, out string? problem);

        Assert.False(done);
        Assert.Contains("Cannot bypass", problem);
        Assert.False(gray.IsBypassed);
        Assert.Equal(version, gray.Version); // the "what if" check did not touch the real node
    }

    [Fact]
    public void Connecting_IntoABypassedNode_ChecksThePassedType()
    {
        // Grayscale bypassed with nothing connected -> Otsu is fine for now; connecting colour into it later
        // would send colour into Otsu: rejected like any other widening wire.
        var graph = new Graph();
        var source = graph.AddNode(new ImageSourceNode());
        var gray = graph.AddNode(new GrayscaleNode());
        var otsu = graph.AddNode(new OtsuThresholdNode());
        Assert.True(graph.TrySetBypassed(gray.Id, true, out _));
        Connect(graph, gray, GrayscaleNode.OutputPort, otsu, ThresholdNodeBase.InputPort);

        ConnectResult result = graph.Connect(source.Id, "out", gray.Id, GrayscaleNode.InputPort);

        Assert.Equal(ConnectionError.BreaksDownstreamTypes, result.Error);
    }

    [Fact]
    public void TurningTheBypassOff_IsCheckedToo()
    {
        // Mask -> Grayscale (bypassed: passes the MASK) -> Connected components (needs a mask). Turning the
        // bypass off would feed it a gray image: refused.
        var graph = new Graph();
        var mask = graph.AddNode(new MaskFilterNode());
        var gray = graph.AddNode(new GrayscaleNode());
        var components = graph.AddNode(new ConnectedComponentsNode());
        Connect(graph, mask, "out", gray, GrayscaleNode.InputPort);
        Assert.True(graph.TrySetBypassed(gray.Id, true, out _));
        Connect(graph, gray, GrayscaleNode.OutputPort, components, ConnectedComponentsNode.InputPort);

        Assert.False(graph.TrySetBypassed(gray.Id, false, out string? problem));
        Assert.Contains("Cannot turn off", problem);
        Assert.True(gray.IsBypassed);
    }

    // ---- evaluation ----

    [Fact]
    public void BypassedNode_PassesACopyOfItsInput()
    {
        var graph = new Graph();
        var source = graph.AddNode(new ImageSourceNode());
        var filter = graph.AddNode(new ImageFilterNode()); // would invert the image
        Connect(graph, source, "out", filter, "in");
        Assert.True(graph.TrySetBypassed(filter.Id, true, out _));

        using EvaluationCache cache = GraphEvaluator.Evaluate(graph);

        Assert.Equal(NodeStatus.Bypassed, cache.GetOutcome(filter.Id)!.Status);
        Mat passed = cache.GetImage(filter.Id, "out")!;
        Assert.Equal(new Vec3b(10, 20, 30), passed.At<Vec3b>(0, 0)); // not inverted
        Assert.False(ReferenceEquals(passed, cache.GetImage(source.Id, "out"))); // own copy: disposed separately
        Assert.Null(cache.GetDuration(filter.Id)); // it did not compute
    }

    [Fact]
    public void SwitchingTheBypass_RecomputesWithTheSameCache()
    {
        var graph = new Graph();
        var source = graph.AddNode(new ImageSourceNode());
        var filter = graph.AddNode(new ImageFilterNode());
        Connect(graph, source, "out", filter, "in");
        using var cache = new EvaluationCache();
        GraphEvaluator.Evaluate(graph.CreateSnapshot(), cache);
        Assert.Equal(new Vec3b(245, 235, 225), cache.GetImage(filter.Id, "out")!.At<Vec3b>(0, 0));

        Assert.True(graph.TrySetBypassed(filter.Id, true, out _));
        EvaluationStats stats = GraphEvaluator.Evaluate(graph.CreateSnapshot(), cache);

        Assert.Equal(1, stats.Computed); // only the bypassed node; the source is reused
        Assert.Equal(new Vec3b(10, 20, 30), cache.GetImage(filter.Id, "out")!.At<Vec3b>(0, 0));
    }

    [Fact]
    public void OutputsWithoutData_SkipTheNodesBehind_WithAClearMessage()
    {
        var graph = new Graph();
        var mask = graph.AddNode(new MaskSourceNode());
        var components = graph.AddNode(new ConnectedComponentsNode());
        var colorize = graph.AddNode(new ColorizeLabelsNode());
        Connect(graph, mask, "out", components, ConnectedComponentsNode.InputPort);
        Connect(graph, components, ConnectedComponentsNode.LabelsPort, colorize, ColorizeLabelsNode.InputPort);
        Assert.True(graph.TrySetBypassed(components.Id, true, out _));

        using EvaluationCache cache = GraphEvaluator.Evaluate(graph);

        NodeOutcome outcome = cache.GetOutcome(colorize.Id)!;
        Assert.Equal(NodeStatus.Skipped, outcome.Status);
        Assert.Contains("bypassed", outcome.Message);
    }

    // ---- saving ----

    [Fact]
    public void Bypass_IsSavedAndLoaded_AndLeftOutWhenOff()
    {
        NodeRegistry registry = NodeRegistry.CreateDefault();
        var graph = new Graph();
        var blur = graph.AddNode(new GaussianBlurNode());
        var invert = graph.AddNode(new InvertNode());
        Assert.True(graph.TrySetBypassed(blur.Id, true, out _));

        GraphDocument document = GraphSerializer.ToDocument(graph, registry, projectDirectory: null);
        string json = JsonSerializer.Serialize(document, GraphJsonOptions.Instance);
        GraphDocument loaded = JsonSerializer.Deserialize<GraphDocument>(json, GraphJsonOptions.Instance)!;
        Graph restored = GraphSerializer.FromDocument(loaded, registry, projectDirectory: null).Graph;

        Assert.True(restored.FindNode(blur.Id)!.IsBypassed);
        Assert.False(restored.FindNode(invert.Id)!.IsBypassed);
        Assert.Equal(1, json.Split("\"bypassed\"").Length - 1); // only the bypassed node writes the flag
    }

    private static void Connect(Graph graph, Node from, string output, Node to, string input)
    {
        ConnectResult result = graph.Connect(from.Id, output, to.Id, input);
        Assert.True(result.IsSuccess, result.Message);
    }

    /// <summary>A 4x4 mask with one white pixel.</summary>
    private sealed class MaskSourceNode : Node
    {
        public MaskSourceNode() => AddOutput("out", "Mask", PortType.BinaryMask);

        protected override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
        {
            Mat mask = outputs.CreateImage("out");
            mask.Create(4, 4, MatType.CV_8UC1);
            mask.SetTo(Scalar.All(0));
            mask.Set(1, 1, (byte)255);
        }
    }
}
