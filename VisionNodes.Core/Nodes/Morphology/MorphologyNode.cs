using System.ComponentModel;
using OpenCvSharp;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;

namespace VisionNodes.Core.Nodes.Morphology;

/// <summary>Basic morphological operations (own enum: a stable name in project files).</summary>
public enum MorphologyOperation
{
    [Description("Shrinks objects: a pixel stays foreground only if the WHOLE element fits inside the object.")]
    Erode,

    [Description("Grows objects: a pixel becomes foreground if the element touches the object anywhere.")]
    Dilate,

    [Description("Erode then dilate: removes small specks and thin bridges, keeps big shapes.")]
    Open,

    [Description("Dilate then erode: fills small holes and gaps, keeps big shapes.")]
    Close,

    [Description("Dilate minus erode: the outline of the objects.")]
    Gradient,

    [Description("Original minus opening: the small bright details that opening removed.")]
    TopHat,

    [Description("Closing minus original: the small holes that closing filled.")]
    BlackHat
}

/// <summary>Shape of the structuring element.</summary>
public enum StructuringElementShape
{
    [Description("A full square: fastest; makes corners square (objects grow and shrink as boxes).")]
    Rectangle,

    [Description("A disc: the same in every direction; keeps round shapes round. Usually the best choice.")]
    Ellipse,

    [Description("A plus sign: only horizontal and vertical neighbours (4-connectivity).")]
    Cross
}

[Node("morphology.basic", "Morphology", Category = "Morphology",
    Description = "Erosion, dilation, opening, closing, gradient, top-hat and black-hat on a mask or a gray image.")]
public sealed class MorphologyNode : Node
{
    public const string InputPort = "in";
    public const string OutputPort = "out";

    public MorphologyNode()
    {
        // Binary AND grayscale morphology in one node: on a gray image erosion is a local minimum and
        // dilation a local maximum; on a 0/255 mask the same formulas give the classic binary operations.
        // The output follows the input with BinaryMask as the most specific type: mask in -> mask out
        // (every operation maps 0/255 to 0/255), gray in -> gray out.
        AddInput(InputPort, "Image", PortType.GrayImage);
        AddOutput(OutputPort, "Result", PortType.BinaryMask, typeFrom: [InputPort]);
    }

    [Param("Operation")]
    public MorphologyOperation Operation
    {
        get => _operation;
        set => SetParameter(ref _operation, value);
    }
    private MorphologyOperation _operation = MorphologyOperation.Open;

    [Param("Shape")]
    public StructuringElementShape Shape
    {
        get => _shape;
        set => SetParameter(ref _shape, value);
    }
    private StructuringElementShape _shape = StructuringElementShape.Ellipse;

    [Param("Radius", Min = 1, Max = 25, Description = "Element size: (2 x radius + 1) pixels.")]
    public int Radius
    {
        get => _radius;
        set => SetParameter(ref _radius, value);
    }
    private int _radius = 1;

    [Param("Iterations", Min = 1, Max = 10, Description = "How many times the operation is repeated.")]
    public int Iterations
    {
        get => _iterations;
        set => SetParameter(ref _iterations, value);
    }
    private int _iterations = 1;

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        int radius = Radius;
        int iterations = Iterations;
        ArgumentOutOfRangeException.ThrowIfLessThan(radius, 1, nameof(Radius));
        ArgumentOutOfRangeException.ThrowIfLessThan(iterations, 1, nameof(Iterations));

        // The structuring element is itself a small Mat (a 0/1 matrix) - native memory, so "using".
        using Mat element = Cv2.GetStructuringElement(ToOpenCv(Shape), new Size(2 * radius + 1, 2 * radius + 1));

        Cv2.MorphologyEx(inputs.GetImage(InputPort), outputs.CreateImage(OutputPort),
            ToOpenCv(Operation), element, iterations: iterations);
    }

    // Explicit mapping instead of casting the enums: our enum values do not have to match
    // OpenCV's numbers, and a new OpenCV member cannot silently change the meaning of a file.
    private static MorphTypes ToOpenCv(MorphologyOperation operation) => operation switch
    {
        MorphologyOperation.Erode => MorphTypes.Erode,
        MorphologyOperation.Dilate => MorphTypes.Dilate,
        MorphologyOperation.Open => MorphTypes.Open,
        MorphologyOperation.Close => MorphTypes.Close,
        MorphologyOperation.Gradient => MorphTypes.Gradient,
        MorphologyOperation.TopHat => MorphTypes.TopHat,
        MorphologyOperation.BlackHat => MorphTypes.BlackHat,
        _ => throw new ArgumentOutOfRangeException(nameof(operation), operation, null)
    };

    private static MorphShapes ToOpenCv(StructuringElementShape shape) => shape switch
    {
        StructuringElementShape.Rectangle => MorphShapes.Rect,
        StructuringElementShape.Ellipse => MorphShapes.Ellipse,
        StructuringElementShape.Cross => MorphShapes.Cross,
        _ => throw new ArgumentOutOfRangeException(nameof(shape), shape, null)
    };
}

[Node("morphology.fill-holes", "Fill holes", Category = "Morphology",
    Description = "Fills every hole inside the objects of a mask (background not connected to the image border).")]
public sealed class FillHolesNode : Node
{
    public const string InputPort = "in";
    public const string OutputPort = "out";

    public FillHolesNode()
    {
        AddInput(InputPort, "Mask", PortType.BinaryMask);
        AddOutput(OutputPort, "Mask", PortType.BinaryMask);
    }

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        Mat mask = inputs.GetImage(InputPort);

        // A hole is background that CANNOT be reached from the outside. So: flood the outside, and whatever
        // background is left over must be a hole.
        // 1. A 1-pixel black frame around the mask: the outside is then one connected area, even where
        //    objects touch the image border.
        using var padded = new Mat();
        Cv2.CopyMakeBorder(mask, padded, 1, 1, 1, 1, BorderTypes.Constant, Scalar.All(0));
        // 2. Flood fill from the corner: all outside background becomes 255 (our own copy is modified, not the input).
        Cv2.FloodFill(padded, new Point(0, 0), Scalar.All(255));
        // 3. Invert: the outside and the objects become 0, only the holes stay 255.
        Cv2.BitwiseNot(padded, padded);
        // 4. Objects OR holes = objects with filled holes.
        using var holes = new Mat(padded, new Rect(1, 1, mask.Cols, mask.Rows));
        Cv2.BitwiseOr(mask, holes, outputs.CreateImage(OutputPort));
    }
}
