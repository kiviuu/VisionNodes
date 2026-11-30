using OpenCvSharp;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.Conversion;
using VisionNodes.Core.Nodes.Filters;
using VisionNodes.Core.Nodes.IO;

namespace VisionNodes.Core.Tests.Nodes;

public sealed class BasicNodesTests : IDisposable
{
    // Polish letters on purpose: this is exactly the case where Cv2.ImRead fails on Windows.
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "VisionNodes.Tests", "zażółć gęślą jaźń " + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    /// <summary>Writes a small BGR PNG and returns its path.</summary>
    private string WriteTestPng(Scalar color)
    {
        Directory.CreateDirectory(_directory);
        string path = Path.Combine(_directory, "próbka.png");
        using var image = new Mat(8, 8, MatType.CV_8UC3, color);
        Cv2.ImEncode(".png", image, out byte[] bytes);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    [Fact]
    public void LoadGrayBlur_Pipeline_Succeeds()
    {
        var graph = new Graph();
        var load = graph.AddNode(new LoadImageNode { FilePath = WriteTestPng(new Scalar(10, 20, 30)) });
        var gray = graph.AddNode(new GrayscaleNode());
        var blur = graph.AddNode(new GaussianBlurNode { Sigma = 2.0 });
        graph.Connect(load.Id, LoadImageNode.OutputPort, gray.Id, GrayscaleNode.InputPort);
        graph.Connect(gray.Id, GrayscaleNode.OutputPort, blur.Id, GaussianBlurNode.InputPort);

        using EvaluationCache result = GraphEvaluator.Evaluate(graph);

        Assert.All(graph.Nodes, n => Assert.Equal(NodeStatus.Succeeded, result.GetOutcome(n.Id)?.Status));
        Mat output = result.GetImage(blur.Id, GaussianBlurNode.OutputPort)!;
        Assert.Equal(MatType.CV_8UC1, output.Type());
        // 0.114*10 + 0.587*20 + 0.299*30 = 21.85 -> 22; blurring a constant image keeps it constant.
        Assert.Equal(22, output.At<byte>(4, 4));
    }

    [Fact]
    public void LoadImage_MissingFile_Fails()
    {
        var graph = new Graph();
        var load = graph.AddNode(new LoadImageNode { FilePath = Path.Combine(_directory, "nope.png") });

        using EvaluationCache result = GraphEvaluator.Evaluate(graph);

        Assert.Equal(NodeStatus.Failed, result.GetOutcome(load.Id)?.Status);
    }

    [Fact]
    public void LoadImage_NoPath_Fails()
    {
        var graph = new Graph();
        var load = graph.AddNode(new LoadImageNode());

        using EvaluationCache result = GraphEvaluator.Evaluate(graph);

        Assert.Equal(new NodeOutcome(NodeStatus.Failed, "No file selected."), result.GetOutcome(load.Id));
    }

    [Fact]
    public void GaussianBlur_InvalidSigma_Fails()
    {
        var graph = new Graph();
        var load = graph.AddNode(new LoadImageNode { FilePath = WriteTestPng(Scalar.All(0)) });
        var blur = graph.AddNode(new GaussianBlurNode { Sigma = 0 });
        graph.Connect(load.Id, LoadImageNode.OutputPort, blur.Id, GaussianBlurNode.InputPort);

        using EvaluationCache result = GraphEvaluator.Evaluate(graph);

        Assert.Equal(NodeStatus.Failed, result.GetOutcome(blur.Id)?.Status);
    }

    [Fact]
    public void GaussianBlur_SmoothsASingleBrightPixel()
    {
        // A synthetic source instead of a file: the test controls every pixel.
        var graph = new Graph();
        var source = graph.AddNode(new DotSourceNode());
        var blur = graph.AddNode(new GaussianBlurNode { Sigma = 1.0, KernelRadius = 2 });
        graph.Connect(source.Id, "out", blur.Id, GaussianBlurNode.InputPort);

        using EvaluationCache result = GraphEvaluator.Evaluate(graph);

        Mat output = result.GetImage(blur.Id, GaussianBlurNode.OutputPort)!;
        byte center = output.At<byte>(5, 5);
        byte neighbour = output.At<byte>(5, 6);
        Assert.InRange(center, 1, 254);     // energy spread out from the 255 pixel
        Assert.InRange(neighbour, 1, center); // neighbours got some, but less than the center
    }

    /// <summary>11x11 black gray image with one white pixel in the middle.</summary>
    private sealed class DotSourceNode : Node
    {
        public DotSourceNode() => AddOutput("out", "Image", PortType.GrayImage);

        protected override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
        {
            var image = new Mat(11, 11, MatType.CV_8UC1, Scalar.All(0));
            image.Set(5, 5, (byte)255);
            outputs.SetImage("out", image);
        }
    }
}
