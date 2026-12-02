using System.Text.Json;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Export.Python;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.Conversion;
using VisionNodes.Core.Nodes.Filters;
using VisionNodes.Core.Nodes.IO;
using VisionNodes.Core.Nodes.Segmentation;
using VisionNodes.Core.Nodes.Thresholding;
using VisionNodes.Core.Nodes.Utility;
using VisionNodes.Core.Registry;
using VisionNodes.Core.Serialization;
using VisionNodes.Core.Tests.Model;

namespace VisionNodes.Core.Tests.Model;

public class RerouteTests
{
    private static readonly NodeRegistry Registry = NodeRegistry.CreateDefault();

    private static void Connect(Graph graph, Node from, string output, Node to, string input) =>
        Assert.True(graph.Connect(from.Id, output, to.Id, input).IsSuccess);

    [Fact]
    public void ImageReroute_PassesTheTypeThatArrives()
    {
        var graph = new Graph();
        var source = graph.AddNode(new ImageSourceNode());
        var gray = graph.AddNode(new GrayscaleNode());
        var reroute = graph.AddNode(new RerouteNode());
        var otsu = graph.AddNode(new OtsuThresholdNode());
        Connect(graph, source, "out", gray, GrayscaleNode.InputPort);
        Connect(graph, gray, GrayscaleNode.OutputPort, reroute, RerouteNode.InputPort);

        Assert.Equal(PortType.GrayImage, graph.GetOutputType(reroute.Id, RerouteNode.OutputPort));
        Connect(graph, reroute, RerouteNode.OutputPort, otsu, ThresholdNodeBase.InputPort); // gray fits Otsu
        // Colour into the point would turn it colour - which Otsu behind it cannot take.
        Assert.False(graph.Connect(source.Id, "out", reroute.Id, RerouteNode.InputPort, replaceExisting: true).IsSuccess);
    }

    [Fact]
    public void Reroute_IsExpandedAway_TheWireGoesStraightThrough()
    {
        var graph = new Graph();
        var source = graph.AddNode(new ImageSourceNode());
        var first = graph.AddNode(new RerouteNode());
        var second = graph.AddNode(new RerouteNode());
        var blur = graph.AddNode(new GaussianBlurNode());
        Connect(graph, source, "out", first, RerouteNode.InputPort);
        Connect(graph, first, RerouteNode.OutputPort, second, RerouteNode.InputPort);
        Connect(graph, second, RerouteNode.OutputPort, blur, GaussianBlurNode.InputPort);

        GraphSnapshot snapshot = graph.CreateSnapshot();
        using EvaluationCache cache = GraphEvaluator.Evaluate(graph);

        Assert.DoesNotContain(snapshot.Nodes, n => n is RerouteNode);
        Assert.Equal(source.Id, snapshot.GetInputConnection(blur.Id, GaussianBlurNode.InputPort)!.SourceNodeId);
        Assert.Equal(new OutputRef(source.Id, "out"), snapshot.ResolveAlias(new OutputRef(second.Id, RerouteNode.OutputPort)));
        Assert.Equal(NodeStatus.Succeeded, cache.GetOutcome(blur.Id)!.Status);
    }

    [Fact]
    public void NumberReroute_CarriesANumber_AndSurvivesTheProjectFile()
    {
        var graph = new Graph();
        var source = graph.AddNode(new LoadImageNode()); // registered: the project file needs every node's type
        var gray = graph.AddNode(new GrayscaleNode());
        var otsu = graph.AddNode(new OtsuThresholdNode());
        var components = graph.AddNode(new ConnectedComponentsNode());
        var reroute = graph.AddNode(new RerouteNode { Carries = RerouteKind.Labels });
        var colours = graph.AddNode(new ColorizeLabelsNode());
        Connect(graph, source, LoadImageNode.OutputPort, gray, GrayscaleNode.InputPort);
        Connect(graph, gray, GrayscaleNode.OutputPort, otsu, ThresholdNodeBase.InputPort);
        Connect(graph, otsu, ThresholdNodeBase.MaskPort, components, ConnectedComponentsNode.InputPort);
        Connect(graph, components, ConnectedComponentsNode.LabelsPort, reroute, RerouteNode.InputPort);
        Connect(graph, reroute, RerouteNode.OutputPort, colours, ColorizeLabelsNode.InputPort);

        Graph loaded = GraphSerializer.FromDocument(GraphSerializer.ToDocument(graph, Registry, null), Registry, null).Graph;

        var copy = (RerouteNode)loaded.FindNode(reroute.Id)!;
        Assert.Equal(PortType.Labels, copy.Outputs[0].Type);
        Assert.Equal(2, loaded.Connections.Count(c => c.SourceNodeId == reroute.Id || c.TargetNodeId == reroute.Id));
    }

    [Fact]
    public void Reroute_CannotBeBypassed_AndIsLeftOutOfAPythonExport()
    {
        var graph = new Graph();
        var load = graph.AddNode(new LoadImageNode());
        var blurA = graph.AddNode(new GaussianBlurNode());
        var reroute = graph.AddNode(new RerouteNode());
        var blurB = graph.AddNode(new MedianBlurNode());
        Connect(graph, load, LoadImageNode.OutputPort, blurA, GaussianBlurNode.InputPort);
        Connect(graph, blurA, GaussianBlurNode.OutputPort, reroute, RerouteNode.InputPort);
        Connect(graph, reroute, RerouteNode.OutputPort, blurB, MedianBlurNode.InputPort);

        Assert.False(graph.TrySetBypassed(reroute.Id, true, out _));
        string code = PythonExporter.Export(graph, graph, [], Registry).Code;
        Assert.Contains("cv2.medianBlur(gaussian_blur, 3)", code); // straight from the blur, no variable for the point
        Assert.DoesNotContain("reroute", code);
    }
}
