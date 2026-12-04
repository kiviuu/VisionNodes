using OpenCvSharp;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.Scripting;
using VisionNodes.Core.Nodes.Utility;
using VisionNodes.Core.Registry;
using VisionNodes.Core.Scripting;
using VisionNodes.Core.Serialization;
using VisionNodes.Core.Tests.Export;

namespace VisionNodes.Core.Tests.Scripting;

/// <summary>
/// The code's variables in the parameter panel (like a script's public fields in Unity): found by reading the code,
/// stored as the node's changes only, and set in the code's module before every call.
/// </summary>
public sealed class PythonVariablesTests
{
    [Fact]
    public void EveryKindOfDeclaration_IsFound_WithItsRangeChoicesAndDescription()
    {
        IReadOnlyList<PythonVariable> found = PythonVariables.Parse("""
            import numpy as np
            sigma: float = 2.0        # 0..10 blur strength
            min_size: int = 50        # 0..5000
            invert: bool = False
            method: str = "otsu"      # otsu | li | yen
            title: str = 'a # not a comment'
            """);

        Assert.Equal(["sigma", "min_size", "invert", "method", "title"], found.Select(v => v.Name));
        PythonVariable sigma = found[0];
        Assert.Equal((PythonVariableType.Float, 2.0, 0.0, 10.0, "blur strength", 2), (sigma.Type, sigma.Default, sigma.Min, sigma.Max, sigma.Description, sigma.Line));
        Assert.Equal((PythonVariableType.Int, (object)50L), (found[1].Type, found[1].Default));
        Assert.Equal(false, found[2].Default);
        Assert.Equal(["otsu", "li", "yen"], found[3].Choices);
        Assert.Equal("a # not a comment", found[4].Default);
        Assert.Empty(found[4].Choices);
    }

    [Theory]
    [InlineData("_private: float = 1.0")]       // Python's convention: private
    [InlineData("    inside: float = 1.0")]     // not at module level (inside a function or a class)
    [InlineData("plain = 1.0")]                 // no type: a constant of the code, not a setting
    [InlineData("size: int = 2 * 8")]           // not a plain value
    [InlineData("items: list = [1, 2]")]        // a type the panel has no editor for
    [InlineData("flag: bool = 1")]              // a bool must be True / False
    public void WhatIsNotASetting_StaysHidden(string line)
    {
        Assert.Empty(PythonVariables.Parse(line));
    }

    [Fact]
    public void ADefaultOutsideItsRange_StartsAtTheEdge_AndChoicesIncludeTheCodesValue()
    {
        IReadOnlyList<PythonVariable> found = PythonVariables.Parse("k: int = 99  # 0..10\nm: str = \"x\"  # a | b");

        Assert.Equal(10L, found[0].Default);
        Assert.Equal(["x", "a", "b"], found[1].Choices);
    }

    [Fact]
    public void AValue_IsAcceptedOnlyInItsTypeRangeAndChoices()
    {
        IReadOnlyList<PythonVariable> found = PythonVariables.Parse("f: float = 1.0  # 0..5\ni: int = 1\nb: bool = True\ns: str = \"a\"  # a | b");

        Assert.Equal(3.0, found[0].Accept(3L));          // an int is a fine float
        Assert.Equal(5.0, found[0].Accept(80.0));        // clamped to the range
        Assert.Equal(4L, found[1].Accept(4.0));          // a whole double is a fine int
        Assert.Null(found[1].Accept(4.5));
        Assert.Null(found[2].Accept("yes"));
        Assert.Null(found[3].Accept("c"));               // not one of the choices
        Assert.Equal("b", found[3].Accept("b"));
    }

    private static PythonNode Node(string code) => new() { Code = code };

    [Fact]
    public void OnlyChanges_AreStored_AndAValueBackAtTheCodes_IsForgotten()
    {
        PythonNode node = Node("a: float = 1.0\nb: int = 2\ndef process(image):\n    return image\n");
        long version = node.Version;

        node.SetVariable("a", 3.5);
        Assert.Equal("{\"a\":3.5}", node.VariableValues);
        Assert.True(node.Version > version); // a parameter like any other: undo, re-evaluation

        node.SetVariable("a", 1.0);
        Assert.Equal("", node.VariableValues);
    }

    [Fact]
    public void AStoredValue_ThatNoLongerFits_FallsBackToTheCode()
    {
        PythonNode node = Node("mode: str = \"a\"  # a | b\n");
        node.SetVariable("mode", "b");

        node.Code = "mode: str = \"a\"  # a | c\n"; // "b" is no longer a choice
        Assert.Equal("a", node.ValueOf(node.Variables[0]));

        node.Code = "mode: int = 3\n"; // another type
        Assert.Equal(3L, node.ValueOf(node.Variables[0]));
    }

    [Fact]
    public void TheValues_SurviveSavingAndLoading()
    {
        var graph = new Graph();
        PythonNode node = graph.AddNode(Node("level: int = 10  # 0..255\nname: str = \"x\"\n"));
        node.SetVariable("level", 200L);
        node.SetVariable("name", "y");

        NodeRegistry registry = NodeRegistry.CreateDefault();
        GraphDocument document = GraphSerializer.ToDocument(graph, registry, projectDirectory: null);
        Graph loaded = GraphSerializer.FromDocument(document, registry, projectDirectory: null).Graph;

        var copy = (PythonNode)loaded.FindNode(node.Id)!;
        Assert.Equal(200L, copy.ValueOf(copy.Variables[0]));
        Assert.Equal("y", copy.ValueOf(copy.Variables[1]));
    }

    [PythonNodeFact]
    public void TheCode_GetsThePanelsValues_InTheirTypes_WithoutANewApproval()
    {
        // Approved once; changing a variable is not changing the code - it keeps running.
        PythonNode node = PythonNodeTestRuntime.Node("image: Gray -> result: Image, kind: Number", """
            level: int = 1
            scale: float = 1.0
            def process(image):
                return image * 0 + level, float(isinstance(level, int) and isinstance(scale, float))
            """);
        node.SetVariable("level", 77L);
        node.SetVariable("scale", 2L); // stored as a whole number - the code must still get a float

        using EvaluationCache cache = Evaluate(node);

        Assert.Equal(NodeStatus.Succeeded, cache.GetOutcome(node.Id)!.Status);
        Assert.Equal(77, cache.GetImage(node.Id, "result.image")!.At<byte>(0, 0));
        Assert.Equal(1.0, cache.GetNumber(node.Id, "kind.number"));
    }

    [PythonNodeFact]
    public void AnotherValue_IsUsedByTheNextCall_InTheSameWorker()
    {
        PythonNode node = PythonNodeTestRuntime.Node("image: Gray -> result: Image", "level: int = 5\ndef process(image):\n    return image * 0 + level\n");

        using (EvaluationCache first = Evaluate(node))
        {
            Assert.Equal(5, first.GetImage(node.Id, "result.image")!.At<byte>(0, 0));
        }
        node.SetVariable("level", 9L);
        using EvaluationCache second = Evaluate(node);

        Assert.Equal(9, second.GetImage(node.Id, "result.image")!.At<byte>(0, 0));
    }

    private static EvaluationCache Evaluate(PythonNode node)
    {
        var graph = new Graph();
        graph.AddNode(node);
        var source = graph.AddNode(new ConstantNode(PortType.GrayImage, new Mat(4, 4, MatType.CV_8UC1, Scalar.All(10))));
        Assert.True(graph.Connect(source.Id, "out", node.Id, node.Inputs[0].Id).IsSuccess);
        return GraphEvaluator.Evaluate(graph);
    }
}
