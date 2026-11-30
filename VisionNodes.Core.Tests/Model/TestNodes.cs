using OpenCvSharp;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;

namespace VisionNodes.Core.Tests.Model;

// Reusable test doubles: tiny nodes with trivial, predictable processing.
// Note: Node.Evaluate is "protected internal" in Core. Overriding it from ANOTHER assembly
// must be written as "protected override" (the internal part does not cross assemblies).

/// <summary>Base for nodes that only declare ports and are never evaluated (port/graph tests).</summary>
internal abstract class PortsOnlyNode : Node
{
    protected override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken) =>
        throw new NotSupportedException("This test node is not meant to be evaluated.");
}

/// <summary>Produces a 4x4 BGR image filled with (10, 20, 30) (like "Load image").</summary>
internal sealed class ImageSourceNode : Node
{
    public ImageSourceNode() => AddOutput("out", "Image", PortType.Image);

    protected override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken) =>
        outputs.SetImage("out", new Mat(4, 4, MatType.CV_8UC3, new Scalar(10, 20, 30)));
}

/// <summary>Image in, image out; inverts pixels (like "Gaussian blur").</summary>
internal sealed class ImageFilterNode : Node
{
    public ImageFilterNode()
    {
        AddInput("in", "Image", PortType.Image);
        AddOutput("out", "Result", PortType.Image);
    }

    protected override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken) =>
        Cv2.BitwiseNot(inputs.GetImage("in"), outputs.CreateImage("out"));
}

/// <summary>Image in, gray image out (like "Grayscale").</summary>
internal sealed class ToGrayNode : Node
{
    public ToGrayNode()
    {
        AddInput("in", "Image", PortType.Image);
        AddOutput("out", "Gray", PortType.GrayImage);
    }

    protected override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken) =>
        Cv2.CvtColor(inputs.GetImage("in"), outputs.CreateImage("out"), ColorConversionCodes.BGR2GRAY);
}

/// <summary>Two image inputs, one output (like "Blend" or "Subtract").</summary>
internal sealed class ImageBlendNode : Node
{
    public ImageBlendNode()
    {
        AddInput("a", "A", PortType.Image);
        AddInput("b", "B", PortType.Image);
        AddOutput("out", "Result", PortType.Image);
    }

    protected override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken) =>
        Cv2.Add(inputs.GetImage("a"), inputs.GetImage("b"), outputs.CreateImage("out"));
}

/// <summary>Mask in, mask out (like "Erode").</summary>
internal sealed class MaskFilterNode : Node
{
    public MaskFilterNode()
    {
        AddInput("in", "Mask", PortType.BinaryMask);
        AddOutput("out", "Mask", PortType.BinaryMask);
    }

    protected override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken) =>
        inputs.GetImage("in").CopyTo(outputs.CreateImage("out"));
}
