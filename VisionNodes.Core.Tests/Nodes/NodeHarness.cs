using OpenCvSharp;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;

namespace VisionNodes.Core.Tests.Nodes;

/// <summary>Outputs a clone of a given image (lets a test feed any Mat into a node).</summary>
internal sealed class MatSourceNode : Node
{
    private readonly Mat _image;

    public MatSourceNode(PortType type, Mat image)
    {
        _image = image; // shared with snapshot copies (shallow copy) - fine, it is only read
        AddOutput("out", "Image", type);
    }

    protected override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken) =>
        outputs.SetImage("out", _image.Clone());
}

/// <summary>Runs a single node on a given input image.</summary>
internal static class NodeHarness
{
    /// <summary>Evaluates "source -> node" and asserts success. The caller disposes the returned cache.</summary>
    public static EvaluationCache Run(Node node, Mat input, PortType inputType, string inputPort = "in") =>
        Run(node, (inputPort, input, inputType));

    /// <summary>
    /// Evaluates a node with one source per input, e.g. <c>Run(node, ("a", imageA, PortType.GrayImage),
    /// ("b", imageB, PortType.Image))</c>, and asserts success. The caller disposes the returned cache.
    /// </summary>
    public static EvaluationCache Run(Node node, params (string Port, Mat Image, PortType Type)[] inputs)
    {
        EvaluationCache cache = RunUnchecked(node, inputs);
        NodeOutcome? outcome = cache.GetOutcome(node.Id);
        Assert.True(outcome?.Status == NodeStatus.Succeeded, outcome?.Message);
        return cache;
    }

    /// <summary>Like <see cref="Run(Node, (string, Mat, PortType)[])"/>, but the node may fail (tests of user errors).</summary>
    public static EvaluationCache RunUnchecked(Node node, params (string Port, Mat Image, PortType Type)[] inputs)
    {
        var graph = new Graph();
        graph.AddNode(node);
        foreach ((string port, Mat image, PortType type) in inputs)
        {
            var source = graph.AddNode(new MatSourceNode(type, image));
            ConnectResult connected = graph.Connect(source.Id, "out", node.Id, port);
            Assert.True(connected.IsSuccess, connected.Message);
        }
        return GraphEvaluator.Evaluate(graph);
    }

    /// <summary>Copies pixels into a managed array (fine for small test images).</summary>
    public static byte[] Pixels(Mat mat)
    {
        mat.GetArray(out byte[] data);
        return data;
    }

    /// <summary>8-bit gray image from an array of values (row by row).</summary>
    public static Mat GrayFrom(int rows, int cols, byte[] values)
    {
        var mat = new Mat(rows, cols, MatType.CV_8UC1);
        mat.SetArray(values);
        return mat;
    }

    /// <summary>Two noisy "objects": about half the pixels near 70, the rest near 170. Deterministic.</summary>
    public static Mat NoisyBimodal(int seed, int size = 120)
    {
        // System.Random with a fixed seed: the same "random" image on every run and on every machine.
        // (OpenCV's Cv2.Randn uses one global generator shared by all tests running in parallel.)
        var random = new Random(seed);
        var values = new byte[size * size];
        for (int i = 0; i < values.Length; i++)
        {
            int center = random.Next(2) == 0 ? 70 : 170;
            values[i] = (byte)Math.Clamp(center + random.Next(-40, 41), 0, 255);
        }
        return GrayFrom(size, size, values);
    }
}
