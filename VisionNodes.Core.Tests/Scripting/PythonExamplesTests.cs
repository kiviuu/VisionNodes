using OpenCvSharp;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.Scripting;
using VisionNodes.Core.Nodes.Utility;
using VisionNodes.Core.Scripting;
using VisionNodes.Core.Tests.Export;

namespace VisionNodes.Core.Tests.Scripting;

/// <summary>The Python node's built-in examples: approved as part of the app, and each one really works.</summary>
public sealed class PythonExamplesTests
{
    public static TheoryData<string> Names => new(PythonExamples.All.Select(e => e.Name));

    private static PythonExample Example(string name) => PythonExamples.All.Single(e => e.Name == name);

    [Fact]
    public void EveryExample_IsApproved_AndAnEditOfItIsNot()
    {
        foreach (PythonExample example in PythonExamples.All)
        {
            Assert.True(PythonNode.IsApproved(example.Code, runtime: null), example.Name);
            Assert.True(PythonNode.IsApproved(example.Code.ReplaceLineEndings("\r\n"), runtime: null), example.Name);
            Assert.False(PythonNode.IsApproved(example.Code + "\nimport os\n", runtime: null), example.Name);
        }
    }

    [Fact]
    public void EveryExample_HasAValidSignature()
    {
        foreach (PythonExample example in PythonExamples.All)
        {
            PythonSignature.Parse(example.Signature); // throws with the mistake
        }
    }

    [ScikitImageTheory]
    [MemberData(nameof(Names))]
    public void TheExample_Runs_AndPrintsNothing(string name)
    {
        PythonExample example = Example(name);
        PythonNodeTestRuntime.Install(); // NOT trusted there: the example must be approved by itself
        var node = new PythonNode { Signature = example.Signature, Code = example.Code };

        using EvaluationCache cache = Evaluate(node);

        NodeOutcome outcome = cache.GetOutcome(node.Id)!;
        Assert.True(outcome.Status == NodeStatus.Succeeded, outcome.Message);
        Assert.Null(outcome.Message); // a warning of scikit-image (a deprecated call) would show as "Printed"
        foreach (PortDefinition output in node.Outputs.Where(p => p.Type != PortType.Number))
        {
            Assert.False(cache.GetImage(node.Id, output.Id)!.Empty(), $"{name}: {output.DisplayName}");
        }
    }

    [ScikitImageFact]
    public void TheWatershed_SplitsTwoTouchingCircles()
    {
        PythonExample example = Example("Split touching objects (watershed)");
        PythonNodeTestRuntime.Install();
        var node = new PythonNode { Signature = example.Signature, Code = example.Code };

        using EvaluationCache cache = Evaluate(node);

        Assert.Equal(2, cache.GetNumber(node.Id, "count.number"));
    }

    /// <summary>Two touching bright circles on a dark background - as an image, a grey image or a mask.</summary>
    private static Mat Circles(PortType type)
    {
        var gray = new Mat(80, 90, MatType.CV_8UC1, Scalar.All(30));
        Cv2.Circle(gray, new Point(30, 40), 16, Scalar.All(200), -1);
        Cv2.Circle(gray, new Point(58, 40), 16, Scalar.All(200), -1);
        switch (type)
        {
            case PortType.BinaryMask:
                Cv2.Threshold(gray, gray, 100, 255, ThresholdTypes.Binary);
                return gray;
            case PortType.Image:
                var colour = new Mat();
                Cv2.CvtColor(gray, colour, ColorConversionCodes.GRAY2BGR);
                gray.Dispose();
                return colour;
            default:
                return gray;
        }
    }

    private static EvaluationCache Evaluate(PythonNode node)
    {
        var graph = new Graph();
        graph.AddNode(node);
        foreach (PortDefinition input in node.Inputs)
        {
            var source = graph.AddNode(new ConstantNode(input.Type, Circles(input.Type)));
            Assert.True(graph.Connect(source.Id, "out", node.Id, input.Id).IsSuccess);
        }
        return GraphEvaluator.Evaluate(graph);
    }
}
