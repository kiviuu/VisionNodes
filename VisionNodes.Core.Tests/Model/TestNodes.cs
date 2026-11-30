using VisionNodes.Core.Model;

namespace VisionNodes.Core.Tests.Model;

// Reusable test doubles: nodes that only declare ports (no processing yet).

/// <summary>Produces a color image (like "Load image").</summary>
internal sealed class ImageSourceNode : Node
{
    public ImageSourceNode() => AddOutput("out", "Image", PortType.Image);
}

/// <summary>Image in, image out (like "Gaussian blur").</summary>
internal sealed class ImageFilterNode : Node
{
    public ImageFilterNode()
    {
        AddInput("in", "Image", PortType.Image);
        AddOutput("out", "Result", PortType.Image);
    }
}

/// <summary>Image in, gray image out (like "Grayscale").</summary>
internal sealed class ToGrayNode : Node
{
    public ToGrayNode()
    {
        AddInput("in", "Image", PortType.Image);
        AddOutput("out", "Gray", PortType.GrayImage);
    }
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
}

/// <summary>Mask in, mask out (like "Erode").</summary>
internal sealed class MaskFilterNode : Node
{
    public MaskFilterNode()
    {
        AddInput("in", "Mask", PortType.BinaryMask);
        AddOutput("out", "Mask", PortType.BinaryMask);
    }
}
