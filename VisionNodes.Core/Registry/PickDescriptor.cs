using VisionNodes.Core.Model;

namespace VisionNodes.Core.Registry;

/// <summary>A point or a rectangle in image pixels. A point has <see cref="Width"/> = <see cref="Height"/> = 0.</summary>
public readonly record struct PickRegion(int X, int Y, int Width, int Height);

/// <summary>
/// The checked, ready-to-use form of <see cref="PickOnImageAttribute"/>: which parameters to read and write
/// and which input image they refer to. Built once by the registry, like <see cref="ParameterDescriptor"/>.
/// </summary>
public sealed class PickDescriptor
{
    internal PickDescriptor(PickShape shape, string inputPortId, ParameterDescriptor x, ParameterDescriptor y,
        ParameterDescriptor? width, ParameterDescriptor? height)
    {
        Shape = shape;
        InputPortId = inputPortId;
        X = x;
        Y = y;
        Width = width;
        Height = height;
    }

    public PickShape Shape { get; }

    /// <summary>The input whose image the coordinates refer to.</summary>
    public string InputPortId { get; }

    public ParameterDescriptor X { get; }

    public ParameterDescriptor Y { get; }

    /// <summary>Null for a point.</summary>
    public ParameterDescriptor? Width { get; }

    /// <summary>Null for a point.</summary>
    public ParameterDescriptor? Height { get; }

    /// <summary>The node's current point / rectangle.</summary>
    public PickRegion Read(Node node) => new(
        (int)X.GetValue(node)!,
        (int)Y.GetValue(node)!,
        Width is null ? 0 : (int)Width.GetValue(node)!,
        Height is null ? 0 : (int)Height.GetValue(node)!);

    /// <summary>
    /// Writes a picked region into the node's parameters (through their setters, so the node's Version
    /// changes and the evaluation recomputes it). A point ignores the size.
    /// </summary>
    public void Write(Node node, PickRegion region)
    {
        X.SetValue(node, region.X);
        Y.SetValue(node, region.Y);
        Width?.SetValue(node, region.Width);
        Height?.SetValue(node, region.Height);
    }
}
