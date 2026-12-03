using OpenCvSharp;
using VisionNodes.Core.Batch;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.IO;
using VisionNodes.Core.Nodes.Scripting;
using VisionNodes.Core.Registry;
using VisionNodes.Core.Scripting;
using VisionNodes.Core.Serialization;
using VisionNodes.Core.Tests.Export;

namespace VisionNodes.Core.Tests.Scripting;

/// <summary>
/// The ONE Python setup every test with Python nodes uses (PythonNode.Runtime is static, and test classes run in
/// parallel): confirmed, with VISIONNODES_PYTHON as the interpreter when it is set, without an interpreter otherwise.
/// </summary>
internal static class PythonNodeTestRuntime
{
    private static readonly Lazy<PythonRuntime> Shared = new(() =>
    {
        var runtime = new PythonRuntime(Path.Combine(Path.GetTempPath(), "visionnodes-tests", "python-node-" + Guid.NewGuid().ToString("N")),
            new PythonWorkerOptions { MemoryBytes = 1024L * 1024 * 1024 });
        runtime.AcknowledgeRisks();
        if (PythonEnvironment.NodeExecutable is { } python)
        {
            runtime.UseInterpreter(python);
        }
        return runtime;
    });

    public static PythonRuntime Install()
    {
        PythonNode.Runtime = Shared.Value;
        return Shared.Value;
    }

    /// <summary>A node with this code, approved (as if the user had typed it).</summary>
    public static PythonNode Node(string signature, string code)
    {
        Install().Trust.Trust(code);
        return new PythonNode { Signature = signature, Code = code };
    }
}

public sealed class PythonSignatureTests
{
    [Fact]
    public void ASignature_GivesInputsAndOutputs_InOrder()
    {
        PythonSignature signature = PythonSignature.Parse(" image : Image , mask:mask , k: Number -> result: Gray, count: NUMBER ");

        Assert.Equal([new("image", PythonPortType.Image), new("mask", PythonPortType.Mask), new("k", PythonPortType.Number)], signature.Inputs);
        Assert.Equal([new("result", PythonPortType.Gray), new("count", PythonPortType.Number)], signature.Outputs);
        Assert.Equal("image: Image, mask: Mask, k: Number -> result: Gray, count: Number", signature.ToString());
    }

    [Fact]
    public void ANameWithoutAType_IsAnImage_AndNoInputsAreAllowed()
    {
        Assert.Equal(PythonPortType.Image, PythonSignature.Parse("a -> b").Outputs[0].Type);
        Assert.Empty(PythonSignature.Parse(" -> noise: Image").Inputs);
    }

    [Theory]
    [InlineData("image: Image", "exactly one \"->\"")]
    [InlineData("a -> b -> c", "exactly one \"->\"")]
    [InlineData("image: Image ->", "no output")]
    [InlineData("image: Picture -> r", "not a type")]
    [InlineData("image: 2 -> r", "not a type")]
    [InlineData("class: Image -> r", "cannot be the name")]
    [InlineData("1st -> r", "cannot be the name")]
    [InlineData("a, a -> r", "Two inputs are called 'a'")]
    [InlineData("a,, b -> r", "empty input")]
    [InlineData("a: Image: Gray -> r", "one name and one type")]
    public void Mistakes_AreExplained(string text, string expected)
    {
        var error = Assert.Throws<FormatException>(() => PythonSignature.Parse(text));
        Assert.Contains(expected, error.Message);
    }
}

public sealed class PythonNodeTests
{
    private static readonly NodeRegistry Registry = NodeRegistry.CreateDefault();

    [Fact]
    public void ThePorts_FollowTheSignature()
    {
        var node = new PythonNode { Signature = "image: Gray, k: Number -> mask: Mask, regions: Labels, count: Number" };

        Assert.Equal(["image.gray", "k.number"], node.Inputs.Select(p => p.Id));
        Assert.Equal(["image", "k"], node.Inputs.Select(p => p.DisplayName));
        Assert.Equal([PortType.GrayImage, PortType.Number], node.Inputs.Select(p => p.Type));
        Assert.Equal([PortType.BinaryMask, PortType.Labels, PortType.Number], node.Outputs.Select(p => p.Type));
    }

    [Fact]
    public void AMistakeInTheSignature_KeepsThePorts_AndFailsTheNode()
    {
        var node = new PythonNode();
        IReadOnlyList<PortDefinition> before = node.Inputs;

        node.Signature = "image: Picture -> result";

        Assert.Same(before, node.Inputs);
        Assert.Contains("not a type", node.SignatureError);
        using EvaluationCache cache = Evaluate(node, out _);
        Assert.Contains("not a type", cache.GetOutcome(node.Id)!.Message);
    }

    [Fact]
    public void AWire_OnAPortThatChangedItsType_IsRemoved_OthersStay()
    {
        var graph = new Graph();
        var source = graph.AddNode(new PythonNode { Signature = "-> a: Image, b: Number" });
        var node = graph.AddNode(new PythonNode { Signature = "image: Image, k: Number -> result: Image" });
        Assert.True(graph.Connect(source.Id, "a.image", node.Id, "image.image").IsSuccess);
        Assert.True(graph.Connect(source.Id, "b.number", node.Id, "k.number").IsSuccess);

        node.Signature = "image: Gray, k: Number -> result: Image";
        IReadOnlyList<Connection> removed = graph.DisconnectMissingPorts();

        Assert.Equal("image.image", Assert.Single(removed).TargetPortId);
        Assert.NotNull(graph.GetInputConnection(node.Id, "k.number"));
    }

    [Fact]
    public void CodeThatIsNotApproved_DoesNotRun()
    {
        PythonNodeTestRuntime.Install();
        // A comment nobody approved: exactly this text is unknown, however harmless the rest.
        var node = new PythonNode { Code = $"# {Guid.NewGuid()}\ndef process(image):\n    return image\n" };

        using EvaluationCache cache = Evaluate(node, out _);

        NodeOutcome outcome = cache.GetOutcome(node.Id)!;
        Assert.Equal(NodeStatus.Failed, outcome.Status);
        Assert.Contains("not approved", outcome.Message);
    }

    [Fact]
    public void TheDefaultCode_IsApproved_AsPartOfTheApp()
    {
        Assert.True(PythonNode.IsApproved(PythonNode.DefaultCode, runtime: null));
        Assert.True(PythonNode.IsApproved(PythonNode.DefaultCode.ReplaceLineEndings("\r\n"), runtime: null));
        Assert.False(PythonNode.IsApproved(PythonNode.DefaultCode + " ", runtime: null));
    }

    [Fact]
    public void TheDefaultCode_ShowsOneVariableOfEachKind()
    {
        // A new node teaches the variables at once: a slider, a drop-down and a check box in its parameters.
        IReadOnlyList<PythonVariable> variables = new PythonNode().Variables;

        Assert.Equal(["amount", "channel", "enabled"], variables.Select(v => v.Name));
        Assert.Equal(PythonVariableType.Float, variables[0].Type);
        Assert.Equal((0.0, 1.0), (variables[0].Min, variables[0].Max));
        Assert.Equal(["all", "red", "green", "blue"], variables[1].Choices);
        Assert.Equal(PythonVariableType.Bool, variables[2].Type);
    }

    [Fact]
    public void AnEarlierDefaultCode_IsStillApproved()
    {
        // Projects saved before the default changed: their untouched default code must not ask for a review.
        const string earlier = "import numpy as np\n# scikit-image, e.g.: from skimage import filters, morphology, segmentation, exposure\n\n" +
                               "def process(image):\n    # image: a numpy array, uint8 - H x W x 3 (RGB) for colour, H x W for grey.\n" +
                               "    # Return an array; floats in 0..1 (scikit-image's results) are scaled to 0..255.\n    return 255 - image"; // (a C# raw string ends without the last line break)

        Assert.True(PythonNode.IsDefaultCode(earlier));
        Assert.True(PythonNode.IsApproved(earlier, runtime: null));
    }

    [PythonNodeFact]
    public void TheDefaultCode_Computes_WithItsVariables()
    {
        PythonNodeTestRuntime.Install();
        var node = new PythonNode(); // the default code: approved as part of the app
        using var colour = new Mat(4, 5, MatType.CV_8UC3, new Scalar(10, 20, 30)); // B, G, R

        Assert.Equal(new Vec3b(245, 235, 225), Compute(node, colour)); // all channels inverted
        node.SetVariable("channel", "red");
        Assert.Equal(new Vec3b(10, 20, 225), Compute(node, colour)); // only red (RGB in the code, BGR here)
        node.SetVariable("amount", 0.5);
        Assert.Equal(new Vec3b(10, 20, 127), Compute(node, colour)); // half way: (30 + 225) / 2, truncated
        node.SetVariable("enabled", false);
        Assert.Equal(new Vec3b(10, 20, 30), Compute(node, colour)); // switched off: unchanged

        static Vec3b Compute(PythonNode node, Mat image)
        {
            using EvaluationCache cache = Evaluate(node, out _, image);
            Assert.Equal(NodeStatus.Succeeded, cache.GetOutcome(node.Id)!.Status);
            return cache.GetImage(node.Id, "result.image")!.At<Vec3b>(1, 1);
        }
    }

    [Fact]
    public void SignatureCodeAndWires_SurviveSavingAndLoading()
    {
        var graph = new Graph();
        var source = graph.AddNode(new PythonNode { Signature = "-> a: Gray" });
        var node = graph.AddNode(new PythonNode { Signature = "image: Gray -> mask: Mask, count: Number", Code = "def process(image):\n    return image > 0, 1\n" });
        Assert.True(graph.Connect(source.Id, "a.gray", node.Id, "image.gray").IsSuccess);

        GraphDocument document = GraphSerializer.ToDocument(graph, Registry, projectDirectory: null);
        Graph loaded = GraphSerializer.FromDocument(document, Registry, projectDirectory: null).Graph;

        var copy = (PythonNode)loaded.FindNode(node.Id)!;
        Assert.Equal(node.Code, copy.Code);
        Assert.Equal(["mask.mask", "count.number"], copy.Outputs.Select(p => p.Id));
        Assert.NotNull(loaded.GetInputConnection(node.Id, "image.gray"));
    }

    [PythonNodeFact]
    public void ApprovedCode_Computes_EveryKindOfOutput()
    {
        PythonNode node = PythonNodeTestRuntime.Node("image: Gray, k: Number -> mask: Mask, regions: Labels, scaled: Image, count: Number", """
            import numpy as np

            def process(image, k):
                mask = image > 100
                regions = np.where(mask, 7, 0)
                return mask, regions, image / 255.0 * k, float(mask.sum())
            """);
        using var gray = new Mat(4, 5, MatType.CV_8UC1, Scalar.All(0));
        gray.Set(1, 2, (byte)200);
        gray.Set(3, 4, (byte)255);

        using EvaluationCache cache = Evaluate(node, out Graph graph, gray, 0.5);

        Assert.Equal(NodeStatus.Succeeded, cache.GetOutcome(node.Id)!.Status);
        Mat mask = cache.GetImage(node.Id, "mask.mask")!;
        Assert.Equal(255, mask.At<byte>(1, 2));
        Assert.Equal(0, mask.At<byte>(0, 0));
        Mat regions = cache.GetImage(node.Id, "regions.labels")!;
        Assert.Equal(MatType.CV_32SC1, regions.Type());
        Assert.Equal(7, regions.At<int>(3, 4));
        Assert.Equal(128, cache.GetImage(node.Id, "scaled.image")!.At<byte>(3, 4)); // 1.0 * 0.5 in 0..1 -> 127.5 -> 128
        Assert.Equal(2, cache.GetNumber(node.Id, "count.number"));
    }

    [PythonNodeFact]
    public void AnErrorInTheCode_FailsTheNode_WithTheLineOfTheCode()
    {
        PythonNode node = PythonNodeTestRuntime.Node(PythonNode.DefaultSignature, "def process(image):\n    return image / undefined_name\n");

        using EvaluationCache cache = Evaluate(node, out _);

        NodeOutcome outcome = cache.GetOutcome(node.Id)!;
        Assert.Equal(NodeStatus.Failed, outcome.Status);
        Assert.Contains("NameError", outcome.Message);
        Assert.Contains("line 2", outcome.Message);
    }

    [PythonNodeFact]
    public void AMissingPackage_IsExplained_InTheNodesError()
    {
        PythonNode node = PythonNodeTestRuntime.Node(PythonNode.DefaultSignature, "import no_such_package_xyz\n\ndef process(image):\n    return image\n");

        using EvaluationCache cache = Evaluate(node, out _);

        string message = cache.GetOutcome(node.Id)!.Message!;
        Assert.StartsWith("ModuleNotFoundError", message);
        Assert.Contains("is not installed in the interpreter of Python nodes", message);
        Assert.Contains("-m pip install no_such_package_xyz", message);
    }

    [Fact]
    public void AnOptionalInput_IsMarkedWithAQuestionMark_OnInputsOnly()
    {
        PythonSignature signature = PythonSignature.Parse("image: Gray, mask: Mask?, extra? -> result: Image");

        Assert.Equal([false, true, true], signature.Inputs.Select(p => p.Optional));
        Assert.Equal(PythonPortType.Image, signature.Inputs[2].Type); // "extra?" - no type: an Image
        Assert.Equal("image: Gray, mask: Mask?, extra: Image? -> result: Image", signature.ToString());
        Assert.Contains("an output cannot be optional", Assert.Throws<FormatException>(() => PythonSignature.Parse("image -> result: Image?")).Message);

        var node = new PythonNode { Signature = "image: Gray, mask: Mask? -> result: Image" };
        Assert.Equal([false, true], node.Inputs.Select(p => p.Optional));
    }

    [Fact]
    public void MakingAnInputOptional_KeepsItsWire()
    {
        var graph = new Graph();
        var source = graph.AddNode(new PythonNode { Signature = "-> a: Mask" });
        var node = graph.AddNode(new PythonNode { Signature = "image: Image, mask: Mask -> result: Image" });
        Assert.True(graph.Connect(source.Id, "a.mask", node.Id, "mask.mask").IsSuccess);

        node.Signature = "image: Image, mask: Mask? -> result: Image";
        graph.DisconnectMissingPorts();

        Assert.NotNull(graph.GetInputConnection(node.Id, "mask.mask")); // the same port: only "may stay open" changed
    }

    [PythonNodeFact]
    public void AnOptionalInputLeftOpen_IsNone_InTheCode()
    {
        PythonNode node = PythonNodeTestRuntime.Node("image: Gray, mask: Mask?, k: Number? -> result: Image, open: Number", """
            def process(image, mask, k):
                return image, float((mask is None) + (k is None))
            """);
        var graph = new Graph();
        graph.AddNode(node);
        var source = graph.AddNode(new ConstantNode(PortType.GrayImage, new Mat(4, 4, MatType.CV_8UC1, Scalar.All(9))));
        Assert.True(graph.Connect(source.Id, "out", node.Id, "image.gray").IsSuccess);

        using EvaluationCache cache = GraphEvaluator.Evaluate(graph);

        Assert.True(cache.GetOutcome(node.Id)!.Status == NodeStatus.Succeeded, cache.GetOutcome(node.Id)!.Message);
        Assert.Equal(2, cache.GetNumber(node.Id, "open.number")); // both optional inputs: None
    }

    [PythonNodeFact]
    public void WhatTheCodePrints_IsShownOnTheNode()
    {
        PythonNode node = PythonNodeTestRuntime.Node(PythonNode.DefaultSignature, """
            def process(image):
                print("mean", image.mean())
                return image
            """);

        using EvaluationCache cache = Evaluate(node, out _);

        NodeOutcome outcome = cache.GetOutcome(node.Id)!;
        Assert.Equal(NodeStatus.Succeeded, outcome.Status);
        Assert.Equal("Printed:\nmean 50.0", outcome.Message);
    }

    [PythonNodeFact]
    public void WhatTheCodePrintedBeforeAnError_IsInTheNodesError_AfterIt()
    {
        PythonNode node = PythonNodeTestRuntime.Node(PythonNode.DefaultSignature, "def process(image):\n    print('got here')\n    return image / undefined_name\n");

        using EvaluationCache cache = Evaluate(node, out _);

        string message = cache.GetOutcome(node.Id)!.Message!;
        Assert.StartsWith("NameError", message);
        Assert.EndsWith("Printed:\ngot here", message);
    }

    [PythonNodeFact]
    public void CodeThatPrintsNothing_LeavesTheNodeWithoutAMessage()
    {
        PythonNode node = PythonNodeTestRuntime.Node(PythonNode.DefaultSignature, "def process(image):\n    return image\n");

        using EvaluationCache cache = Evaluate(node, out _);

        Assert.Null(cache.GetOutcome(node.Id)!.Message);
    }

    [Fact]
    public void TheLineOfAnError_IsTheLastLineOfTheUsersCode()
    {
        const string traceback = """
            ZeroDivisionError: division by zero
            Traceback (most recent call last):
              File "<node code>", line 9, in process
              File "<node code>", line 4, in helper
            Printed:
            line 77 of something else
            """;
        Assert.Equal(4, PythonNode.LineOfError(traceback));
        Assert.Equal(3, PythonNode.LineOfError("SyntaxError: invalid syntax (<node code>, line 3)"));
        Assert.Null(PythonNode.LineOfError("The Python code did not finish within 30 s; its worker was stopped."));
        Assert.Null(PythonNode.LineOfError(null));
    }

    [PythonNodeFact]
    public void TheLineOfARealError_PointsIntoTheCode()
    {
        PythonNode failing = PythonNodeTestRuntime.Node(PythonNode.DefaultSignature,
            "def helper(x):\n    return x / undefined_name\n\ndef process(image):\n    return helper(image)\n");
        PythonNode broken = PythonNodeTestRuntime.Node(PythonNode.DefaultSignature, "def process(image):\n    return image\n\nx = = 1\n");

        using EvaluationCache first = Evaluate(failing, out _);
        using EvaluationCache second = Evaluate(broken, out _);

        Assert.Equal(2, PythonNode.LineOfError(first.GetOutcome(failing.Id)!.Message)); // in helper, not in process
        Assert.Equal(4, PythonNode.LineOfError(second.GetOutcome(broken.Id)!.Message));
    }

    [Fact]
    public void ThePrintedText_ShowsTheLastLines_Cut()
    {
        Assert.Null(PythonNode.PrintedTail(""));
        Assert.Null(PythonNode.PrintedTail("\r\n \n"));
        Assert.Equal("Printed:\na\nb", PythonNode.PrintedTail("a\r\nb\n"));

        string many = string.Join("\n", Enumerable.Range(1, 30).Select(i => $"line {i}"));
        string tail = PythonNode.PrintedTail(many)!;
        Assert.StartsWith($"Printed (last {PythonNode.PrintedLines} lines):\nline 19\n", tail);
        Assert.EndsWith("\nline 30", tail);

        Assert.Equal($"Printed:\n{new string('x', 200)}...", PythonNode.PrintedTail(new string('x', 500)));
    }

    [PythonNodeFact]
    public void ReturningNothing_FailsTheNode()
    {
        PythonNode node = PythonNodeTestRuntime.Node(PythonNode.DefaultSignature, "def process(image):\n    pass\n");

        using EvaluationCache cache = Evaluate(node, out _);

        Assert.Contains("returned None", cache.GetOutcome(node.Id)!.Message);
    }

    [PythonNodeFact]
    public void TheTimeLimit_StopsTheCode()
    {
        PythonNode node = PythonNodeTestRuntime.Node(PythonNode.DefaultSignature, "def process(image):\n    while True:\n        pass\n");
        node.TimeLimit = 1;

        using EvaluationCache cache = Evaluate(node, out _);

        Assert.Contains("did not finish within 1 s", cache.GetOutcome(node.Id)!.Message);
    }

    [PythonNodeFact]
    public void ABatchRun_DoesNotStart_WithUnapprovedCode()
    {
        PythonNodeTestRuntime.Install();
        string folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "visionnodes-tests", "python-batch-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            using (var image = new Mat(8, 8, MatType.CV_8UC3, Scalar.All(90)))
            {
                Cv2.ImWrite(Path.Combine(folder, "a.png"), image); // a folder without images has no plan at all
            }
            var graph = new Graph();
            var source = graph.AddNode(new ImageFolderNode { Folder = folder });
            var node = graph.AddNode(new PythonNode { Code = $"# {Guid.NewGuid()}\ndef process(image):\n    return image\n" });
            var output = graph.AddNode(new OutputNode { Folder = Path.Combine(folder, "out") });
            Assert.True(graph.Connect(source.Id, ImageFolderNode.OutputPort, node.Id, "image.image").IsSuccess);
            Assert.True(graph.Connect(node.Id, "result.image", output.Id, OutputNode.InputPort).IsSuccess);

            Assert.Null(BatchPlan.TryCreate(graph.CreateSnapshot(), out string? error));
            Assert.Contains("1 Python node has code that is not approved", error);

            PythonNodeTestRuntime.Install().Trust.Trust(node.Code); // approved: the plan is made
            Assert.NotNull(BatchPlan.TryCreate(graph.CreateSnapshot(), out string? none));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>The node fed by constants (an image or a number per input, in order), evaluated once.</summary>
    private static EvaluationCache Evaluate(PythonNode node, out Graph graph, params object[] values)
    {
        graph = new Graph();
        graph.AddNode(node);
        int index = 0;
        foreach (PortDefinition input in node.Inputs)
        {
            object value = index < values.Length ? values[index] : input.Type == PortType.Number ? 1.0 : new Mat(8, 8, MatType.CV_8UC3, Scalar.All(50));
            index++;
            var source = graph.AddNode(new ConstantNode(input.Type, value));
            Assert.True(graph.Connect(source.Id, "out", node.Id, input.Id).IsSuccess);
        }
        return GraphEvaluator.Evaluate(graph);
    }
}
