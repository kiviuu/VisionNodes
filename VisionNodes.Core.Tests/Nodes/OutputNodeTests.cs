using OpenCvSharp;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.IO;

namespace VisionNodes.Core.Tests.Nodes;

public class OutputNodeTests
{
    [Fact]
    public void Connected_Succeeds_Unconnected_IsSkipped()
    {
        using var image = new Mat(4, 4, MatType.CV_8UC1, Scalar.All(7));
        var graph = new Graph();
        var source = graph.AddNode(new MatSourceNode(PortType.BinaryMask, image));
        var connected = graph.AddNode(new OutputNode());
        var lonely = graph.AddNode(new OutputNode());

        // A mask is accepted: BinaryMask -> GrayImage -> Image.
        Assert.True(graph.Connect(source.Id, "out", connected.Id, OutputNode.InputPort).IsSuccess);

        using EvaluationCache cache = GraphEvaluator.Evaluate(graph);

        Assert.Equal(NodeStatus.Succeeded, cache.GetOutcome(connected.Id)?.Status);
        Assert.Equal(NodeStatus.Skipped, cache.GetOutcome(lonely.Id)?.Status);
    }

    [Fact]
    public void LabelsCannotBeConnectedDirectly()
    {
        using var labels = new Mat(4, 4, MatType.CV_32SC1, Scalar.All(1));
        var graph = new Graph();
        var source = graph.AddNode(new MatSourceNode(PortType.Labels, labels));
        var output = graph.AddNode(new OutputNode());

        ConnectResult result = graph.Connect(source.Id, "out", output.Id, OutputNode.InputPort);

        Assert.Equal(ConnectionError.IncompatibleTypes, result.Error); // needs "Colorize labels" first
    }
}
