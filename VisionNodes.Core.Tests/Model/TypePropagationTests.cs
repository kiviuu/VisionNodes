using OpenCvSharp;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.Arithmetic;
using VisionNodes.Core.Nodes.Conversion;
using VisionNodes.Core.Nodes.Filters;
using VisionNodes.Core.Nodes.Morphology;
using VisionNodes.Core.Nodes.Thresholding;
using VisionNodes.Core.Registry;
using VisionNodes.Core.Serialization;
using VisionNodes.Core.Tests.Nodes;

namespace VisionNodes.Core.Tests.Model;

/// <summary>Outputs whose type follows an input ("Gaussian blur keeps gray images gray").</summary>
public class TypePropagationTests
{
    private readonly Graph _graph = new();

    /// <summary>A port-only node with one output of the given type (no evaluation needed).</summary>
    private sealed class TypedSource : PortsOnlyNode
    {
        public TypedSource(PortType type) => AddOutput("out", type.ToString(), type);
    }

    private TypedSource Source(PortType type) => _graph.AddNode(new TypedSource(type));

    private GaussianBlurNode Blur() => _graph.AddNode(new GaussianBlurNode());

    private ConnectResult Link(Node from, string fromPort, Node to, string toPort) =>
        _graph.Connect(from.Id, fromPort, to.Id, toPort);

    // ---- Widen ----

    [Theory]
    [InlineData(PortType.BinaryMask, PortType.GrayImage, PortType.GrayImage)]
    [InlineData(PortType.GrayImage, PortType.BinaryMask, PortType.GrayImage)]
    [InlineData(PortType.Image, PortType.GrayImage, PortType.Image)]
    [InlineData(PortType.BinaryMask, PortType.BinaryMask, PortType.BinaryMask)]
    [InlineData(PortType.BinaryMask, PortType.Image, PortType.Image)]
    public void Widen_ReturnsTheMoreGeneralType(PortType a, PortType b, PortType expected)
    {
        Assert.Equal(expected, a.Widen(b));
    }

    [Fact]
    public void Widen_OutsideImageChain_Throws()
    {
        Assert.Throws<ArgumentException>(() => PortType.Labels.Widen(PortType.Image));
    }

    // ---- the type an output gets from its input ----

    [Theory]
    [InlineData(PortType.Image, PortType.Image)]           // colour stays colour
    [InlineData(PortType.GrayImage, PortType.GrayImage)]   // gray stays gray
    [InlineData(PortType.BinaryMask, PortType.GrayImage)]  // a blurred mask is no longer a mask
    public void Blur_OutputFollowsInput(PortType incoming, PortType expected)
    {
        var source = Source(incoming);
        var blur = Blur();
        Link(source, "out", blur, GaussianBlurNode.InputPort);

        Assert.Equal(expected, _graph.GetOutputType(blur.Id, GaussianBlurNode.OutputPort));
    }

    [Theory]
    [InlineData(PortType.BinaryMask, PortType.BinaryMask)] // binary morphology keeps a mask a mask
    [InlineData(PortType.GrayImage, PortType.GrayImage)]   // grayscale morphology
    public void Morphology_OutputFollowsInput(PortType incoming, PortType expected)
    {
        var source = Source(incoming);
        var morphology = _graph.AddNode(new MorphologyNode());
        Link(source, "out", morphology, MorphologyNode.InputPort);

        Assert.Equal(expected, _graph.GetOutputType(morphology.Id, MorphologyNode.OutputPort));
    }

    [Fact]
    public void TypesPropagateThroughChains()
    {
        var gray = Source(PortType.GrayImage);
        var first = Blur();
        var second = Blur();
        Link(gray, "out", first, GaussianBlurNode.InputPort);
        Link(first, GaussianBlurNode.OutputPort, second, GaussianBlurNode.InputPort);

        Assert.Equal(PortType.GrayImage, _graph.GetOutputType(second.Id, GaussianBlurNode.OutputPort));
    }

    [Fact]
    public void UnconnectedInput_IsOptimistic()
    {
        // Nothing connected yet: assume the most specific type the output can have.
        Assert.Equal(PortType.GrayImage, _graph.GetOutputType(Blur().Id, GaussianBlurNode.OutputPort));
    }

    // ---- connecting ----

    [Fact]
    public void GrayThenBlurThenOtsu_Connects()
    {
        // The case that motivated all this.
        var gray = Source(PortType.GrayImage);
        var blur = Blur();
        var otsu = _graph.AddNode(new OtsuThresholdNode());

        Assert.True(Link(gray, "out", blur, GaussianBlurNode.InputPort).IsSuccess);
        Assert.True(Link(blur, GaussianBlurNode.OutputPort, otsu, ThresholdNodeBase.InputPort).IsSuccess);
    }

    [Fact]
    public void ColourThenBlurThenOtsu_IsRejected()
    {
        var colour = Source(PortType.Image);
        var blur = Blur();
        var otsu = _graph.AddNode(new OtsuThresholdNode());
        Link(colour, "out", blur, GaussianBlurNode.InputPort);

        ConnectResult result = Link(blur, GaussianBlurNode.OutputPort, otsu, ThresholdNodeBase.InputPort);

        Assert.Equal(ConnectionError.IncompatibleTypes, result.Error);
        Assert.Contains("(Image)", result.Message);
    }

    [Fact]
    public void ConnectingUpstream_ThatWouldBreakADownstreamWire_IsRejected()
    {
        // blur -> otsu first (blur unconnected: optimistic GrayImage, accepted)...
        var colour = Source(PortType.Image);
        var blur = Blur();
        var otsu = _graph.AddNode(new OtsuThresholdNode());
        Assert.True(Link(blur, GaussianBlurNode.OutputPort, otsu, ThresholdNodeBase.InputPort).IsSuccess);

        // ...then colour -> blur would make the blur output Image and break blur -> otsu.
        ConnectResult result = Link(colour, "out", blur, GaussianBlurNode.InputPort);

        Assert.Equal(ConnectionError.BreaksDownstreamTypes, result.Error);
        Assert.Single(_graph.Connections); // nothing changed
        Assert.True(_graph.CanConnect(colour.Id, "out", blur.Id, GaussianBlurNode.InputPort).Error
                    == ConnectionError.BreaksDownstreamTypes); // the editor greys this input out while dragging
    }

    [Fact]
    public void ReplacingGrayWithColour_ThatWouldBreakDownstream_IsRejected()
    {
        var gray = Source(PortType.GrayImage);
        var colour = Source(PortType.Image);
        var blur = Blur();
        var otsu = _graph.AddNode(new OtsuThresholdNode());
        Link(gray, "out", blur, GaussianBlurNode.InputPort);
        Link(blur, GaussianBlurNode.OutputPort, otsu, ThresholdNodeBase.InputPort);

        ConnectResult result = _graph.Connect(colour.Id, "out", blur.Id, GaussianBlurNode.InputPort, replaceExisting: true);

        Assert.Equal(ConnectionError.BreaksDownstreamTypes, result.Error);
        Assert.Equal(gray.Id, _graph.GetInputConnection(blur.Id, GaussianBlurNode.InputPort)!.SourceNodeId);
    }

    [Fact]
    public void Disconnecting_NeverBreaksDownstream()
    {
        var gray = Source(PortType.GrayImage);
        var blur = Blur();
        var otsu = _graph.AddNode(new OtsuThresholdNode());
        Link(gray, "out", blur, GaussianBlurNode.InputPort);
        Link(blur, GaussianBlurNode.OutputPort, otsu, ThresholdNodeBase.InputPort);

        _graph.RemoveNode(gray.Id);

        // Blur's input is now free: optimistic GrayImage, so blur -> otsu is still valid.
        Assert.Equal(PortType.GrayImage, _graph.GetOutputType(blur.Id, GaussianBlurNode.OutputPort));
        Assert.Single(_graph.Connections);
    }

    // ---- outputs that follow two inputs ----

    private ArithmeticNode Arithmetic() => _graph.AddNode(new ArithmeticNode());

    [Theory]
    [InlineData(PortType.GrayImage, PortType.GrayImage, PortType.GrayImage)]
    [InlineData(PortType.GrayImage, PortType.Image, PortType.Image)]        // the more general one wins
    [InlineData(PortType.Image, PortType.BinaryMask, PortType.Image)]
    [InlineData(PortType.BinaryMask, PortType.BinaryMask, PortType.GrayImage)] // at most GrayImage
    public void Arithmetic_OutputFollowsBothInputs(PortType a, PortType b, PortType expected)
    {
        var arithmetic = Arithmetic();
        Link(Source(a), "out", arithmetic, ArithmeticNode.InputA);
        Link(Source(b), "out", arithmetic, ArithmeticNode.InputB);

        Assert.Equal(expected, _graph.GetOutputType(arithmetic.Id, ArithmeticNode.OutputPort));
    }

    [Fact]
    public void Arithmetic_FreeInput_AddsNothing()
    {
        var arithmetic = Arithmetic();
        Link(Source(PortType.Image), "out", arithmetic, ArithmeticNode.InputB); // A stays free

        Assert.Equal(PortType.Image, _graph.GetOutputType(arithmetic.Id, ArithmeticNode.OutputPort));
    }

    [Fact]
    public void ColourIntoTheSecondInput_ThatWouldBreakDownstream_IsRejected()
    {
        // gray -> A, Arithmetic -> Otsu is fine (GrayImage)... colour -> B would make it Image.
        var arithmetic = Arithmetic();
        var otsu = _graph.AddNode(new OtsuThresholdNode());
        Link(Source(PortType.GrayImage), "out", arithmetic, ArithmeticNode.InputA);
        Assert.True(Link(arithmetic, ArithmeticNode.OutputPort, otsu, ThresholdNodeBase.InputPort).IsSuccess);

        ConnectResult result = Link(Source(PortType.Image), "out", arithmetic, ArithmeticNode.InputB);

        Assert.Equal(ConnectionError.BreaksDownstreamTypes, result.Error);
    }

    [Fact]
    public void PossibleAndWidestTypes_WithTwoFollowedInputs()
    {
        var arithmetic = new ArithmeticNode();
        var applyMask = new ApplyMaskNode(); // follows only its image input, not the mask

        Assert.Equal([PortType.Image, PortType.GrayImage], arithmetic.GetPossibleTypes(arithmetic.Outputs[0]));
        Assert.Equal(PortType.Image, arithmetic.GetWidestType(arithmetic.Outputs[0]));
        Assert.Equal([PortType.Image, PortType.GrayImage, PortType.BinaryMask],
            applyMask.GetPossibleTypes(applyMask.Outputs[0]));
    }

    // ---- declaration rules ----

    private sealed class FollowsMissingInput : PortsOnlyNode
    {
        public FollowsMissingInput() => AddOutput("out", "Out", PortType.GrayImage, typeFrom: ["nope"]);
    }

    private sealed class OutputWiderThanInput : PortsOnlyNode
    {
        public OutputWiderThanInput()
        {
            AddInput("in", "In", PortType.GrayImage);
            AddOutput("out", "Out", PortType.Image, typeFrom: ["in"]); // Image is wider than GrayImage
        }
    }

    [Fact]
    public void InvalidDeclarations_FailWhenTheNodeIsCreated()
    {
        Assert.Throws<InvalidOperationException>(() => new FollowsMissingInput());
        Assert.Throws<InvalidOperationException>(() => new OutputWiderThanInput());
    }

    [Fact]
    public void AcceptedTypes_ListEverythingThatFits()
    {
        Assert.Equal([PortType.Image, PortType.GrayImage, PortType.BinaryMask], PortType.Image.AcceptedTypes());
        Assert.Equal([PortType.GrayImage, PortType.BinaryMask], PortType.GrayImage.AcceptedTypes());
        Assert.Equal([PortType.Labels], PortType.Labels.AcceptedTypes());
    }

    [Fact]
    public void PossibleTypes_OfFollowingOutputs()
    {
        var blur = new GaussianBlurNode();
        var morphology = new MorphologyNode();
        var otsu = new OtsuThresholdNode();

        Assert.Equal([PortType.Image, PortType.GrayImage], blur.GetPossibleTypes(blur.Outputs[0]));
        Assert.Equal([PortType.GrayImage, PortType.BinaryMask], morphology.GetPossibleTypes(morphology.Outputs[0]));
        Assert.Equal([PortType.BinaryMask], otsu.GetPossibleTypes(otsu.Outputs[0]));
    }

    [Fact]
    public void WidestType_IsWhatThePaletteShows()
    {
        var blur = new GaussianBlurNode();

        Assert.Equal(PortType.Image, blur.GetWidestType(blur.Outputs[0]));
    }

    // ---- evaluation ----

    [Theory]
    [InlineData(3)] // colour: Image
    [InlineData(1)] // gray: GrayImage
    public void Evaluation_ValidatesAgainstTheCurrentType(int channels)
    {
        // Before: the evaluator checked the DECLARED type, so a colour blur (3 channels) would have
        // failed "expected CV_8UC1" once the declared type became GrayImage.
        using var image = new Mat(8, 8, MatType.CV_8UC(channels), Scalar.All(100));
        var graph = new Graph();
        var source = graph.AddNode(new MatSourceNode(channels == 3 ? PortType.Image : PortType.GrayImage, image));
        var blur = graph.AddNode(new GaussianBlurNode());
        graph.Connect(source.Id, "out", blur.Id, GaussianBlurNode.InputPort);

        using EvaluationCache cache = GraphEvaluator.Evaluate(graph);

        Assert.Equal(NodeStatus.Succeeded, cache.GetOutcome(blur.Id)?.Status);
        Assert.Equal(channels, cache.GetImage(blur.Id, GaussianBlurNode.OutputPort)!.Channels());
    }

    // ---- loading ----

    [Fact]
    public void ValidGraph_LoadsWhateverTheOrderOfWiresInTheFile()
    {
        // load -> gray -> blur -> otsu, saved with the wires in REVERSE order. Intermediate states while
        // loading are always "more optimistic" than the final one, so every wire is accepted.
        NodeRegistry registry = NodeRegistry.CreateDefault();
        var graph = new Graph();
        var load = graph.AddNode(new VisionNodes.Core.Nodes.IO.LoadImageNode());
        var gray = graph.AddNode(new GrayscaleNode());
        var blur = graph.AddNode(new GaussianBlurNode());
        var otsu = graph.AddNode(new OtsuThresholdNode());
        graph.Connect(load.Id, "out", gray.Id, GrayscaleNode.InputPort);
        graph.Connect(gray.Id, GrayscaleNode.OutputPort, blur.Id, GaussianBlurNode.InputPort);
        graph.Connect(blur.Id, GaussianBlurNode.OutputPort, otsu.Id, ThresholdNodeBase.InputPort);

        GraphDocument document = GraphSerializer.ToDocument(graph, registry, null);
        document.Connections.Reverse();

        Graph loaded = GraphSerializer.FromDocument(document, registry, null).Graph;

        Assert.Equal(3, loaded.Connections.Count);
    }
}
