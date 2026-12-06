using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.Filters;
using VisionNodes.Core.Nodes.Frequency;
using VisionNodes.Core.Nodes.Segmentation;
using VisionNodes.Core.Registry;
using VisionNodes.Core.Tests.Model;

namespace VisionNodes.Core.Tests.Registry;

// ---- test node types (used only through NodeRegistry.FromTypes) ----

internal enum TestMode { First, Second, Third }

[Node("test.all-params", "All params", Category = "Test")]
internal sealed class AllParamsNode : PortsOnlyNode
{
    public AllParamsNode() => AddOutput("out", "Out", PortType.Image);

    [Param("Number", Min = 0, Max = 10)]
    public double Number { get => _number; set => SetParameter(ref _number, value); }
    private double _number = 1.5;

    [Param("Count")]
    public int Count { get => _count; set => SetParameter(ref _count, value); }
    private int _count = 3;

    [Param("Enabled")]
    public bool Enabled { get => _enabled; set => SetParameter(ref _enabled, value); }
    private bool _enabled;

    [Param("Mode")]
    public TestMode Mode { get => _mode; set => SetParameter(ref _mode, value); }
    private TestMode _mode;

    [Param("Folder", Kind = ParamKind.FolderPath)]
    public string? Folder { get => _folder; set => SetParameter(ref _folder, value); }
    private string? _folder;

    // Not a parameter: no [Param], so the registry and the serializer ignore it.
    public string Note { get; set; } = "";
}

[Node("test.duplicate", "Duplicate A")]
internal sealed class DuplicateANode : PortsOnlyNode;

[Node("test.duplicate", "Duplicate B")]
internal sealed class DuplicateBNode : PortsOnlyNode;

[Node("test.list-param", "List param")]
internal sealed class ListParamNode : PortsOnlyNode
{
    [Param("Values")]
    public List<int> Values { get; set; } = new();
}

[Node("test.range-on-bool", "Range on bool")]
internal sealed class RangeOnBoolNode : PortsOnlyNode
{
    [Param("Flag", Min = 0)]
    public bool Flag { get; set; }
}

[Node("test.read-only", "Read-only param")]
internal sealed class ReadOnlyParamNode : PortsOnlyNode
{
    [Param("Value")]
    public double Value => 1;
}

[Node("test.log-from-zero", "Logarithmic from zero")]
internal sealed class LogFromZeroNode : PortsOnlyNode
{
    [Param("Value", Min = 0, Max = 10, Logarithmic = true)] // log(0) = -infinity
    public double Value { get; set; }
}

[Node("test.half-step-int", "Half a step on an int")]
internal sealed class HalfStepIntNode : PortsOnlyNode
{
    [Param("Value", Min = 0, Max = 10, Step = 2.5)] // an int cannot be 2.5
    public int Value { get; set; }
}

[Node("test.step-on-text", "Step on text")]
internal sealed class StepOnTextNode : PortsOnlyNode
{
    [Param("Value", Step = 5)] // steps only make sense for numbers
    public string Value { get; set; } = "";
}

[Node("test.no-default-ctor", "No default ctor")]
internal sealed class NoDefaultCtorNode : PortsOnlyNode
{
    public NoDefaultCtorNode(int size) => AddOutput("out", $"Out {size}", PortType.Image);
}

/// <summary>A parameter written as a plain auto-property: forgets SetParameter.</summary>
[Node("test.forgot-set-parameter", "Forgot SetParameter")]
internal sealed class ForgotSetParameterNode : PortsOnlyNode
{
    [Param("Value")]
    public double Value { get; set; }
}

/// <summary>Base for the [PickOnImage] mistakes below: an input and two coordinate parameters.</summary>
internal abstract class PickTestNode : PortsOnlyNode
{
    protected PickTestNode(bool withInput = true)
    {
        if (withInput)
        {
            AddInput("in", "Image", PortType.Image);
        }
    }

    [Param("X")]
    public int X { get => _x; set => SetParameter(ref _x, value); }
    private int _x;

    [Param("Scale")]
    public double Scale { get => _scale; set => SetParameter(ref _scale, value); }
    private double _scale;
}

[Node("test.pick-unknown", "Pick: unknown parameter")]
[PickOnImage(nameof(X), "Nope")]
internal sealed class PickUnknownParameterNode : PickTestNode;

[Node("test.pick-double", "Pick: double parameter")]
[PickOnImage(nameof(X), nameof(Scale))] // a coordinate must be a whole number of pixels
internal sealed class PickDoubleParameterNode : PickTestNode;

[Node("test.pick-no-input", "Pick: no input")]
[PickOnImage(nameof(X), nameof(X))]
internal sealed class PickWithoutInputNode : PickTestNode
{
    public PickWithoutInputNode() : base(withInput: false)
    {
    }
}

[Node("test.pick-wrong-input", "Pick: wrong input")]
[PickOnImage(nameof(X), nameof(X), Input = "mask")]
internal sealed class PickWrongInputNode : PickTestNode;

[Node("test.pick-points-not-text", "Pick: point list not text")]
[PickOnImage(nameof(X))] // a point list must be a string parameter
internal sealed class PickPointsNotTextNode : PickTestNode;

[Node("test.pick-wrong-output", "Pick: wrong output")]
[PickOnImage(nameof(X), nameof(X), Output = "spectrum")] // the node has no such output
internal sealed class PickWrongOutputNode : PickTestNode;

[Node("test.pick-overlay-not-mask", "Pick: overlay not a mask")]
[PickOnImage(nameof(X), nameof(X), Overlay = "out")] // an overlay is drawn as a mask: an image output cannot be one
internal sealed class PickOverlayNotMaskNode : PickTestNode
{
    public PickOverlayNotMaskNode() => AddOutput("out", "Out", PortType.Image);
}

public class NodeRegistryTests
{
    [Fact]
    public void BuiltInPicks_NameTheirParametersAndInput()
    {
        NodeRegistry registry = NodeRegistry.CreateDefault();

        PickDescriptor seeds = registry.GetDescriptorOf<RegionGrowingNode>().Pick!;
        Assert.Equal(PickShape.Points, seeds.Shape);
        Assert.True(seeds.IsPointList);
        Assert.Equal([nameof(RegionGrowingNode.Seeds)], seeds.Parameters.Select(p => p.Name));
        Assert.Equal(RegionGrowingNode.InputPort, seeds.InputPortId); // default: the first input
        Assert.Null(seeds.OutputPortId); // picked on the input image...
        Assert.Null(seeds.OverlayPortId); // ...with the node's previewed mask over it

        // The notch filter's points lie on its OWN spectrum, the removed spots drawn over it.
        PickDescriptor notches = registry.GetDescriptorOf<NotchFilterNode>().Pick!;
        Assert.True(notches.IsPointList);
        Assert.Equal(NotchFilterNode.SpectrumPort, notches.OutputPortId);
        Assert.Equal(NotchFilterNode.NotchesPort, notches.OverlayPortId);

        PickDescriptor box = registry.GetDescriptorOf<GrabCutNode>().Pick!;
        Assert.Equal(PickShape.Rectangle, box.Shape);
        Assert.Equal([nameof(GrabCutNode.BoxX), nameof(GrabCutNode.BoxY), nameof(GrabCutNode.BoxWidth), nameof(GrabCutNode.BoxHeight)],
            box.Parameters.Select(p => p.Name));

        Assert.Null(registry.GetDescriptorOf<GaussianBlurNode>().Pick); // most nodes have none
    }

    [Fact]
    public void Pick_Rectangle_WritesAndReadsTheParameters()
    {
        PickDescriptor box = NodeRegistry.CreateDefault().GetDescriptorOf<GrabCutNode>().Pick!;
        var node = new GrabCutNode();
        long before = node.Version;

        box.Write(node, [new PickRegion(10, 20, 30, 40)]);

        Assert.Equal((10, 20, 30, 40), (node.BoxX, node.BoxY, node.BoxWidth, node.BoxHeight));
        Assert.Equal([new PickRegion(10, 20, 30, 40)], box.Read(node));
        Assert.NotEqual(before, node.Version); // through the setters: the node will be recomputed
        Assert.Throws<ArgumentException>(() => box.Write(node, [])); // a rectangle is always exactly one
    }

    [Fact]
    public void Pick_PointList_HoldsAnyNumberOfPoints_NoneIncluded()
    {
        PickDescriptor seeds = NodeRegistry.CreateDefault().GetDescriptorOf<RegionGrowingNode>().Pick!;
        var node = new RegionGrowingNode();
        Assert.Empty(seeds.Read(node)); // a new node: nothing picked yet

        seeds.Write(node, [new(1, 2, 0, 0), new(3, 4, 0, 0)]);
        Assert.Equal("1,2; 3,4", node.Seeds);
        Assert.Equal([new(1, 2, 0, 0), new(3, 4, 0, 0)], seeds.Read(node));

        seeds.Write(node, []); // the last region removed
        Assert.Equal("", node.Seeds);

        node.Seeds = "1,2; oops";
        Assert.Empty(seeds.Read(node)); // a typo: no markers; the node itself reports the error
    }

    [Fact]
    public void Default_ContainsBuiltInNodes()
    {
        NodeRegistry registry = NodeRegistry.CreateDefault();

        NodeDescriptor blur = registry.Find("filter.gaussian-blur")!;

        Assert.Equal(typeof(GaussianBlurNode), blur.NodeType);
        Assert.Equal("Filters", blur.Category);
        Assert.Equal(["Sigma", "KernelRadius"], blur.Parameters.Select(p => p.Name));
        Assert.Equal(0.1, blur.Parameters[0].Min);
        Assert.NotNull(registry.Find("io.load-image"));
        Assert.NotNull(registry.Find("convert.grayscale"));
    }

    [Fact]
    public void Create_ReturnsNewInstancesWithFreshIds()
    {
        NodeDescriptor blur = NodeRegistry.CreateDefault().Find("filter.gaussian-blur")!;

        Node a = blur.Create();
        Node b = blur.Create();

        Assert.IsType<GaussianBlurNode>(a);
        Assert.NotEqual(a.Id, b.Id);
    }

    [Fact]
    public void Descriptor_ReadsAllAttributeArguments()
    {
        NodeDescriptor d = NodeRegistry.FromTypes([typeof(AllParamsNode)]).Find("test.all-params")!;

        Assert.Equal(["Number", "Count", "Enabled", "Mode", "Folder"], d.Parameters.Select(p => p.Name));
        ParameterDescriptor number = d.Parameters[0];
        Assert.Equal((0.0, 10.0, true), (number.Min, number.Max, number.IsNumeric));
        Assert.Equal(ParamKind.FolderPath, d.FindParameter("folder")!.Kind); // lookup ignores case
    }

    [Fact]
    public void ParameterAccess_GoesThroughSetter()
    {
        NodeDescriptor d = NodeRegistry.FromTypes([typeof(AllParamsNode)]).Find("test.all-params")!;
        var node = (AllParamsNode)d.Create();

        d.FindParameter("Mode")!.SetValue(node, TestMode.Third);

        Assert.Equal(TestMode.Third, node.Mode);
        Assert.NotEqual(0, node.Version); // changed (versions come from a global counter, so not "1")
    }

    [Fact]
    public void DefaultValue_IsTheValueOfAFreshNode()
    {
        NodeDescriptor blur = NodeRegistry.CreateDefault().GetDescriptorOf<GaussianBlurNode>();
        ParameterDescriptor sigma = blur.FindParameter(nameof(GaussianBlurNode.Sigma))!;
        var node = (GaussianBlurNode)blur.Create();

        Assert.Equal(1.0, sigma.DefaultValue);
        Assert.True(sigma.IsDefault(node));

        node.Sigma = 2.5;
        Assert.False(sigma.IsDefault(node));
    }

    // [Theory] with typeof(...) arguments: typeof is a compile-time constant, so it is allowed in attributes.
    [Theory]
    [InlineData(typeof(ListParamNode))]
    [InlineData(typeof(RangeOnBoolNode))]
    [InlineData(typeof(ReadOnlyParamNode))]
    [InlineData(typeof(LogFromZeroNode))]
    [InlineData(typeof(HalfStepIntNode))]
    [InlineData(typeof(StepOnTextNode))]
    [InlineData(typeof(NoDefaultCtorNode))]
    [InlineData(typeof(ImageFilterNode))] // no [Node] attribute
    [InlineData(typeof(PickUnknownParameterNode))]
    [InlineData(typeof(PickDoubleParameterNode))]
    [InlineData(typeof(PickWithoutInputNode))]
    [InlineData(typeof(PickWrongInputNode))]
    [InlineData(typeof(PickPointsNotTextNode))]
    [InlineData(typeof(PickWrongOutputNode))]
    [InlineData(typeof(PickOverlayNotMaskNode))]
    public void InvalidNodeClasses_AreRejectedAtRegistration(Type nodeType)
    {
        Assert.Throws<InvalidOperationException>(() => NodeRegistry.FromTypes([nodeType]));
    }

    [Fact]
    public void DuplicateTypeIds_AreRejected()
    {
        Assert.Throws<InvalidOperationException>(
            () => NodeRegistry.FromTypes([typeof(DuplicateANode), typeof(DuplicateBNode)]));
    }

    // ---- contract test: catches parameters that do not use SetParameter ----

    public static TheoryData<string> BuiltInParameters()
    {
        var data = new TheoryData<string>();
        foreach (NodeDescriptor node in NodeRegistry.CreateDefault().Nodes)
        {
            foreach (ParameterDescriptor parameter in node.Parameters)
            {
                data.Add($"{node.TypeId}/{parameter.Name}");
            }
        }
        return data;
    }

    /// <summary>
    /// Runs once per parameter of every built-in node, so a new node with a forgotten
    /// SetParameter fails here immediately, with its name in the test list.
    /// A parameter marked AffectsResult = false (a label) must NOT bump it - the mark has to tell the truth too.
    /// </summary>
    [Theory]
    [MemberData(nameof(BuiltInParameters))]
    public void BuiltInParameter_BumpsVersionWhenChanged(string id)
    {
        string[] parts = id.Split('/');
        NodeDescriptor descriptor = NodeRegistry.CreateDefault().Find(parts[0])!;
        ParameterDescriptor parameter = descriptor.FindParameter(parts[1])!;

        Assert.Equal(parameter.AffectsResult, ChangingBumpsVersion(descriptor, parameter));
    }

    [Fact]
    public void ContractCheck_DetectsForgottenSetParameter()
    {
        NodeDescriptor d = NodeRegistry.FromTypes([typeof(ForgotSetParameterNode)]).Nodes[0];

        Assert.False(ChangingBumpsVersion(d, d.Parameters[0]));
    }

    private static bool ChangingBumpsVersion(NodeDescriptor descriptor, ParameterDescriptor parameter)
    {
        Node node = descriptor.Create();
        long before = node.Version;
        parameter.SetValue(node, DifferentValue(parameter.ValueType, parameter.GetValue(node)));
        return node.Version > before;
    }

    private static object DifferentValue(Type type, object? current) => current switch
    {
        double d => d + 1,
        int i => i + 1,
        bool b => !b,
        Enum e => NextEnumValue(type, e),
        _ when type == typeof(string) => (string?)current + "x",
        _ => throw new NotSupportedException(type.Name)
    };

    private static object NextEnumValue(Type type, Enum current)
    {
        Array values = Enum.GetValues(type);
        int index = Array.IndexOf(values, current);
        return values.GetValue((index + 1) % values.Length)!;
    }
}
