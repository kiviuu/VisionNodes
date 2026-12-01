using OpenCvSharp;
using VisionNodes.Core.Algorithms;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;

namespace VisionNodes.Core.Nodes.Arithmetic;

/// <summary>Pixel-by-pixel operations on two images. All results are saturated to 0..255.</summary>
public enum ArithmeticOperation
{
    /// <summary>A + B (above 255 -> 255).</summary>
    Add,

    /// <summary>A - B (below 0 -> 0): what is brighter in A than in B.</summary>
    Subtract,

    /// <summary>|A - B|: where and how much the images differ (change detection, background subtraction).</summary>
    Difference,

    /// <summary>A * B / 255: B works as a dimmer for A (255 = keep, 0 = black).</summary>
    Multiply,

    /// <summary>(1 - Weight) * A + Weight * B: cross-fade between the two images.</summary>
    Blend,

    /// <summary>The darker of the two pixels.</summary>
    Minimum,

    /// <summary>The brighter of the two pixels.</summary>
    Maximum
}

[Node("arithmetic.combine", "Arithmetic", Category = "Arithmetic & logic",
    Description = "Combines two images of the same size pixel by pixel: add, subtract, difference, multiply, blend, min, max.")]
public sealed class ArithmeticNode : Node
{
    public const string InputA = "a";
    public const string InputB = "b";
    public const string OutputPort = "out";

    public ArithmeticNode()
    {
        AddInput(InputA, "A", PortType.Image);
        AddInput(InputB, "B", PortType.Image);
        // The output follows BOTH inputs: gray + gray -> gray, gray + colour -> colour (the gray one is
        // converted up first). At most GrayImage, because a blend of two masks is no longer a mask.
        // (Some operations do keep masks, but a type cannot depend on a parameter: changing the
        // operation would then break wires. Mask logic is a separate node with mask-only inputs.)
        AddOutput(OutputPort, "Result", PortType.GrayImage, typeFrom: [InputA, InputB]);
    }

    [Param("Operation")]
    public ArithmeticOperation Operation
    {
        get => _operation;
        set => SetParameter(ref _operation, value);
    }
    private ArithmeticOperation _operation = ArithmeticOperation.Difference;

    [Param("Weight", Min = 0, Max = 1, Description = "Blend only: 0 = only A, 1 = only B.")]
    public double Weight
    {
        get => _weight;
        set => SetParameter(ref _weight, value);
    }
    private double _weight = 0.5;

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        ArithmeticOperation operation = Operation;
        double weight = Weight;
        if (!(weight is >= 0 and <= 1))
        {
            throw new ArgumentOutOfRangeException(nameof(Weight), weight, "Weight must be between 0 and 1.");
        }

        Mat a = inputs.GetImage(InputA);
        Mat b = inputs.GetImage(InputB);
        InputMatching.RequireSameSize(a, "A", b, "B");

        // Same channel count for both: the wider format wins (as in the output type).
        int channels = Math.Max(a.Channels(), b.Channels());
        Mat left = InputMatching.WithChannels(a, channels, out Mat? convertedA);
        using Mat? ownedA = convertedA; // "using" on null does nothing - no conversion, nothing to free
        Mat right = InputMatching.WithChannels(b, channels, out Mat? convertedB);
        using Mat? ownedB = convertedB;

        Mat result = outputs.CreateImage(OutputPort);
        switch (operation)
        {
            case ArithmeticOperation.Add:
                Cv2.Add(left, right, result);
                break;
            case ArithmeticOperation.Subtract:
                Cv2.Subtract(left, right, result);
                break;
            case ArithmeticOperation.Difference:
                Cv2.Absdiff(left, right, result);
                break;
            case ArithmeticOperation.Multiply:
                // scale 1/255: treats 255 as "1.0", so 255 * x / 255 = x and the result stays in 0..255.
                Cv2.Multiply(left, right, result, 1.0 / 255);
                break;
            case ArithmeticOperation.Blend:
                // alpha * A + beta * B + gamma
                Cv2.AddWeighted(left, 1 - weight, right, weight, 0, result);
                break;
            case ArithmeticOperation.Minimum:
                Cv2.Min(left, right, result);
                break;
            case ArithmeticOperation.Maximum:
                Cv2.Max(left, right, result);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(Operation), operation, null);
        }
    }
}

/// <summary>Logical operations on two masks (set operations on their foreground).</summary>
public enum MaskLogicOperation
{
    /// <summary>Foreground in BOTH masks (intersection).</summary>
    And,

    /// <summary>Foreground in ANY of the masks (union).</summary>
    Or,

    /// <summary>Foreground in exactly one of the masks (where they differ).</summary>
    Xor,

    /// <summary>A AND NOT B: foreground of A with B's foreground removed (difference of sets).</summary>
    AndNot
}

[Node("arithmetic.mask-logic", "Mask logic", Category = "Arithmetic & logic",
    Description = "AND / OR / XOR / AND NOT of two masks: intersection, union, difference of their objects.")]
public sealed class MaskLogicNode : Node
{
    public const string InputA = "a";
    public const string InputB = "b";
    public const string OutputPort = "out";

    public MaskLogicNode()
    {
        AddInput(InputA, "A", PortType.BinaryMask);
        AddInput(InputB, "B", PortType.BinaryMask);
        AddOutput(OutputPort, "Mask", PortType.BinaryMask);
    }

    [Param("Operation")]
    public MaskLogicOperation Operation
    {
        get => _operation;
        set => SetParameter(ref _operation, value);
    }
    private MaskLogicOperation _operation = MaskLogicOperation.And;

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        MaskLogicOperation operation = Operation;
        Mat a = inputs.GetImage(InputA);
        Mat b = inputs.GetImage(InputB);
        InputMatching.RequireSameSize(a, "A", b, "B");

        // Bitwise operations work on every BIT of the 8-bit value. For 0 (00000000) and 255 (11111111)
        // that is the same as the logical operation on "background / foreground".
        Mat result = outputs.CreateImage(OutputPort);
        switch (operation)
        {
            case MaskLogicOperation.And:
                Cv2.BitwiseAnd(a, b, result);
                break;
            case MaskLogicOperation.Or:
                Cv2.BitwiseOr(a, b, result);
                break;
            case MaskLogicOperation.Xor:
                Cv2.BitwiseXor(a, b, result);
                break;
            case MaskLogicOperation.AndNot:
                using (var notB = new Mat())
                {
                    Cv2.BitwiseNot(b, notB);
                    Cv2.BitwiseAnd(a, notB, result);
                }
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(Operation), operation, null);
        }
    }
}

[Node("arithmetic.invert", "Invert", Category = "Arithmetic & logic",
    Description = "Negative: 255 - value. On a mask: NOT, background and objects swap.")]
public sealed class InvertNode : Node
{
    public const string InputPort = "in";
    public const string OutputPort = "out";

    public InvertNode()
    {
        AddInput(InputPort, "Image", PortType.Image);
        // NOT of a 0/255 mask is again a 0/255 mask, so the most specific type is BinaryMask.
        AddOutput(OutputPort, "Result", PortType.BinaryMask, typeFrom: [InputPort]);
    }

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        // For 8-bit values flipping all bits IS 255 - x (e.g. 00000011 -> 11111100: 3 -> 252).
        Cv2.BitwiseNot(inputs.GetImage(InputPort), outputs.CreateImage(OutputPort));
    }
}

/// <summary>What the pixels outside the mask become.</summary>
public enum MaskBackground
{
    Black,
    White
}

[Node("arithmetic.apply-mask", "Apply mask", Category = "Arithmetic & logic",
    Description = "Keeps the image only where the mask is white; everything else becomes black (or white).")]
public sealed class ApplyMaskNode : Node
{
    public const string ImagePort = "image";
    public const string MaskPort = "mask";
    public const string OutputPort = "out";

    public ApplyMaskNode()
    {
        AddInput(ImagePort, "Image", PortType.Image);
        AddInput(MaskPort, "Mask", PortType.BinaryMask);
        // Follows the IMAGE only - the mask just selects pixels. A masked mask is a mask (the background
        // is 0 or 255, never anything in between), so the most specific type is BinaryMask.
        AddOutput(OutputPort, "Result", PortType.BinaryMask, typeFrom: [ImagePort]);
    }

    [Param("Background")]
    public MaskBackground Background
    {
        get => _background;
        set => SetParameter(ref _background, value);
    }
    private MaskBackground _background = MaskBackground.Black;

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        Mat image = inputs.GetImage(ImagePort);
        Mat mask = inputs.GetImage(MaskPort);
        InputMatching.RequireSameSize(image, "Image", mask, "Mask");

        // Fill with the background, then copy the image over it ONLY where mask != 0. CopyTo with a mask
        // writes the selected pixels and leaves the others untouched - hence the fill first.
        Mat result = outputs.CreateImage(OutputPort);
        result.Create(image.Size(), image.Type());
        result.SetTo(Scalar.All(Background == MaskBackground.White ? 255 : 0));
        image.CopyTo(result, mask);
    }
}
