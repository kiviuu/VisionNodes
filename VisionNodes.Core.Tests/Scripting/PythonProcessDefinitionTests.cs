using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.Scripting;
using VisionNodes.Core.Scripting;
using VisionNodes.Core.Tests.Export;

namespace VisionNodes.Core.Tests.Scripting;

public sealed class PythonProcessDefinitionTests
{
    // ---- reading and rewriting the def line ----

    [Theory]
    [InlineData("def process(image):", new[] { "image" })]
    [InlineData("def process( image , mask, ):  # two inputs", new[] { "image", "mask" })] // a trailing comma is Python
    [InlineData("def process():", new string[0])]
    public void APlainDefLine_GivesItsParameters(string line, string[] expected)
    {
        Assert.Equal(expected, PythonProcessDefinition.ParametersOf($"import numpy as np\n\n{line}\n    return 1\n"));
    }

    [Theory]
    [InlineData("def process(image, k=2):\n    pass\n")]                          // a default is an expression: it runs
    [InlineData("def process(image: np.ndarray):\n    pass\n")]                  // a type, too
    [InlineData("def process(*images):\n    pass\n")]
    [InlineData("def process(image,\n            mask):\n    pass\n")]           // over two lines
    [InlineData("def process(a):\n    pass\ndef process(b):\n    pass\n")]       // two definitions: which one counts?
    [InlineData("class X:\n    def process(self, image):\n        pass\n")]       // not at the top level
    [InlineData("print('no process at all')\n")]
    public void AnythingElse_IsLeftToTheUser(string code)
    {
        Assert.Null(PythonProcessDefinition.ParametersOf(code));
        Assert.Null(PythonProcessDefinition.WithParameters(code, ["x"]));
    }

    [Fact]
    public void Rewriting_ChangesOnlyTheNames_AndKeepsTheRestOfTheLine()
    {
        const string code = "import numpy as np\r\ndef process(image):   # the main function\r\n    return image\r\n";

        Assert.Equal("import numpy as np\r\ndef process(image, mask):   # the main function\r\n    return image\r\n",
            PythonProcessDefinition.WithParameters(code, ["image", "mask"]));
    }

    [Fact]
    public void Rewriting_ToTheSameNames_ReturnsTheCodeAsItIs()
    {
        const string code = "def process(image,mask):\n    return image\n";

        Assert.Same(code, PythonProcessDefinition.WithParameters(code, ["image", "mask"]));
    }

    [Fact]
    public void Rewriting_RefusesSomethingThatIsNotAName()
    {
        // The app writes only checked identifiers - never an expression, whatever the caller passes.
        Assert.Null(PythonProcessDefinition.WithParameters("def process(image):\n    pass\n", ["x=__import__('os')"]));
    }

    // ---- the node: ports from the list, the code follows ----

    [Fact]
    public void ChangingTheInputs_RewritesProcess_AndApprovedCodeStaysApproved()
    {
        PythonNodeTestRuntime.Install();
        var node = new PythonNode(); // the app's default code: approved

        node.ChangePorts(PythonSignature.Parse("image: Image, mask: Mask? -> result: Image"));

        Assert.Equal("image: Image, mask: Mask? -> result: Image", node.Signature);
        Assert.Contains("def process(image, mask):", node.Code);
        Assert.True(PythonNode.IsApproved(node.Code, PythonNode.Runtime));
    }

    [Fact]
    public void CodeThatWasNotApproved_StaysNotApproved_AfterTheRewrite()
    {
        PythonNodeTestRuntime.Install();
        var node = new PythonNode { Code = $"# {Guid.NewGuid()}\ndef process(image):\n    return image\n" };

        node.ChangePorts(PythonSignature.Parse("picture: Image -> result: Image"));

        Assert.Contains("def process(picture):", node.Code);
        Assert.False(PythonNode.IsApproved(node.Code, PythonNode.Runtime));
    }

    [Fact]
    public void ADefLineTheAppCannotRewrite_KeepsTheCode_ButTheNodeSaysWhatIsWrong()
    {
        const string code = "def process(image, k=2):\n    return image\n";
        PythonNode node = PythonNodeTestRuntime.Node(PythonNode.DefaultSignature, code);

        node.ChangePorts(PythonSignature.Parse("picture: Image -> result: Image"));
        Assert.Equal(code, node.Code); // the ports changed, the code did not

        // Plain names that do not match: said before Python runs (no interpreter needed for this check).
        node.Code = "def process(image):\n    return image\n";
        PythonNodeTestRuntime.Install().Trust.Trust(node.Code);
        var graph = new Graph();
        graph.AddNode(node);
        var source = graph.AddNode(new ConstantNode(PortType.Image, new OpenCvSharp.Mat(4, 4, OpenCvSharp.MatType.CV_8UC3)));
        Assert.True(graph.Connect(source.Id, "out", node.Id, node.Inputs[0].Id).IsSuccess);
        using EvaluationCache cache = GraphEvaluator.Evaluate(graph);

        NodeOutcome outcome = cache.GetOutcome(node.Id)!;
        Assert.Equal(NodeStatus.Failed, outcome.Status);
        Assert.Contains("process(image) does not take the node's inputs (picture)", outcome.Message);
    }
}
