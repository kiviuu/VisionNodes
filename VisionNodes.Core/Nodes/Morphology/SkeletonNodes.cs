using System.ComponentModel;
using System.Globalization;
using OpenCvSharp;
using OpenCvSharp.XImgProc;
using VisionNodes.Core.Algorithms;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;

namespace VisionNodes.Core.Nodes.Morphology;

/// <summary>Thinning algorithm (both from OpenCV's ximgproc contrib module).</summary>
public enum ThinningMethod
{
    [Description("Zhang-Suen (1984): two alternating sub-iterations peel pixels from opposite sides.")]
    ZhangSuen,

    [Description("Guo-Hall (1989): different deletion rules; usually a slightly thinner, cleaner skeleton.")]
    GuoHall
}

[Node("morphology.thinning", "Skeleton (thinning)", Category = "Morphology",
    Description = "Reduces every object to a 1-pixel-wide centre line that keeps its shape and connectivity.")]
public sealed class ThinningNode : Node
{
    public const string InputPort = "in";
    public const string OutputPort = "out";

    public ThinningNode()
    {
        AddInput(InputPort, "Mask", PortType.BinaryMask);
        AddOutput(OutputPort, "Skeleton", PortType.BinaryMask);
    }

    [Param("Method")]
    public ThinningMethod Method
    {
        get => _method;
        set => SetParameter(ref _method, value);
    }
    private ThinningMethod _method = ThinningMethod.ZhangSuen;

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        // Thinning repeatedly removes boundary pixels whose removal does not split the object or
        // shorten a line end, until nothing can be removed. The result is what is left: the skeleton.
        ThinningTypes type = Method == ThinningMethod.ZhangSuen ? ThinningTypes.ZHANGSUEN : ThinningTypes.GUOHALL;
        CvXImgProc.Thinning(inputs.GetImage(InputPort), outputs.CreateImage(OutputPort), type);
    }
}

/// <summary>Built-in hit-or-miss templates.</summary>
public enum HitOrMissPattern
{
    [Description("Foreground pixels with no foreground neighbour.")]
    IsolatedPoints,

    [Description("Foreground pixels with exactly one foreground neighbour: the ends of skeleton lines.")]
    EndPoints,

    // Stored by name in projects, so adding a value here (not at the end) changes nothing in saved files.
    [Description("Foreground pixels where three or more lines meet (crossing number >= 3): the forks of skeleton lines.")]
    BranchPoints,

    [Description("The template typed into \"Custom kernel\".")]
    Custom
}

[Node("morphology.hit-or-miss", "Hit-or-miss", Category = "Morphology",
    Description = "Finds pixels whose neighbourhood matches a template: 1 = foreground, -1 = background, 0 = any.")]
public sealed class HitOrMissNode : Node
{
    public const string InputPort = "in";
    public const string OutputPort = "out";

    public HitOrMissNode()
    {
        AddInput(InputPort, "Mask", PortType.BinaryMask);
        AddOutput(OutputPort, "Matches", PortType.BinaryMask);
    }

    [Param("Pattern")]
    public HitOrMissPattern Pattern
    {
        get => _pattern;
        set => SetParameter(ref _pattern, value);
    }
    private HitOrMissPattern _pattern = HitOrMissPattern.EndPoints;

    /// <summary>One row per line (or rows separated by ';'); any odd size works. See KernelText.</summary>
    [Param("Custom kernel", Kind = ParamKind.Kernel,
        Description = "Used with Pattern = Custom. One row per line: 1 = foreground, -1 = background, 0 = any.")]
    public string CustomKernel
    {
        get => _customKernel;
        set => SetParameter(ref _customKernel, value);
    }
    private string _customKernel = "-1 -1 -1\n-1  1  1\n-1 -1 -1";

    [Param("Rotations", Description = "Custom pattern only: also match the kernel rotated by 90, 180 and 270 degrees.")]
    public bool Rotations
    {
        get => _rotations;
        set => SetParameter(ref _rotations, value);
    }
    private bool _rotations;

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        Mat mask = inputs.GetImage(InputPort);
        List<int[,]> templates = Pattern switch
        {
            HitOrMissPattern.IsolatedPoints => [IsolatedPointTemplate()],
            HitOrMissPattern.EndPoints => EndPointTemplates(),
            HitOrMissPattern.BranchPoints => BranchPointTemplates(),
            _ => Rotations ? WithRotations(ParseKernel(CustomKernel)) : [ParseKernel(CustomKernel)]
        };

        Mat result = outputs.CreateImage(OutputPort);
        result.Create(mask.Rows, mask.Cols, MatType.CV_8UC1);
        result.SetTo(Scalar.All(0));

        // One hit-or-miss per template, results combined with OR: a pixel is reported
        // if its neighbourhood matches ANY of the templates.
        using var matches = new Mat();
        foreach (int[,] template in templates)
        {
            using Mat kernel = ToKernel(template);
            Cv2.MorphologyEx(mask, matches, MorphTypes.HitMiss, kernel);
            Cv2.BitwiseOr(result, matches, result);
        }
    }

    internal static int[,] IsolatedPointTemplate() => new[,]
    {
        { -1, -1, -1 },
        { -1,  1, -1 },
        { -1, -1, -1 }
    };

    /// <summary>Centre on, exactly one of the 8 neighbours on: one template per neighbour position.</summary>
    internal static List<int[,]> EndPointTemplates()
    {
        var templates = new List<int[,]>();
        for (int row = 0; row < 3; row++)
        {
            for (int col = 0; col < 3; col++)
            {
                if (row == 1 && col == 1)
                {
                    continue;
                }
                int[,] template = IsolatedPointTemplate();
                template[row, col] = 1;
                templates.Add(template);
            }
        }
        return templates;
    }

    /// <summary>
    /// Centre on and a crossing number of 3 or more: one exact template (1 / -1, no "any") for every arrangement of
    /// the 8 neighbours that has it.
    /// </summary>
    /// <remarks>
    /// The crossing number counts the background -> foreground steps on the way once around the centre. It is the
    /// number of separate lines that touch the pixel: 1 at a line's end, 2 on a line, 3 at a fork. Counting the
    /// neighbours instead would be wrong on a thin line: a pixel at a diagonal step of a line has 3 neighbours, but
    /// only 2 lines. A few hand-made Y / T templates miss most forks - a fork on an 8-connected skeleton has dozens of
    /// shapes - so all 256 arrangements are checked once and every one that is a fork becomes a template.
    /// </remarks>
    internal static List<int[,]> BranchPointTemplates()
    {
        // The 8 neighbours in order around the centre (clockwise from the top), as (row, column) of the 3 x 3.
        (int Row, int Col)[] ring = [(0, 1), (0, 2), (1, 2), (2, 2), (2, 1), (2, 0), (1, 0), (0, 0)];
        var templates = new List<int[,]>();
        for (int bits = 0; bits < 256; bits++)
        {
            int steps = 0;
            for (int i = 0; i < 8; i++)
            {
                bool current = (bits & (1 << i)) != 0, next = (bits & (1 << ((i + 1) % 8))) != 0;
                if (!current && next)
                {
                    steps++;
                }
            }
            if (steps < 3)
            {
                continue;
            }
            var template = new int[3, 3];
            template[1, 1] = 1;
            for (int i = 0; i < 8; i++)
            {
                template[ring[i].Row, ring[i].Col] = (bits & (1 << i)) != 0 ? 1 : -1;
            }
            templates.Add(template);
        }
        return templates;
    }

    internal static List<int[,]> WithRotations(int[,] template)
    {
        var templates = new List<int[,]> { template };
        for (int i = 0; i < 3; i++)
        {
            templates.Add(Rotate90(templates[^1]));
        }
        return templates;
    }

    /// <summary>Clockwise: element [r, c] moves to [c, rows - 1 - r] (a 3 x 5 template becomes 5 x 3).</summary>
    private static int[,] Rotate90(int[,] template)
    {
        int rows = template.GetLength(0), columns = template.GetLength(1);
        var rotated = new int[columns, rows];
        for (int r = 0; r < rows; r++)
        {
            for (int c = 0; c < columns; c++)
            {
                rotated[c, rows - 1 - r] = template[r, c];
            }
        }
        return rotated;
    }

    /// <summary>
    /// Parses the typed template (format: see KernelText) and checks that it holds only -1, 0 and 1.
    /// A bad value is a user error, so it throws with a readable message (shown on the node).
    /// </summary>
    internal static int[,] ParseKernel(string text)
    {
        double[,] values = KernelText.Parse(text, "Custom kernel");

        var template = new int[values.GetLength(0), values.GetLength(1)];
        for (int r = 0; r < values.GetLength(0); r++)
        {
            for (int c = 0; c < values.GetLength(1); c++)
            {
                double value = values[r, c];
                if (value is not (-1 or 0 or 1))
                {
                    throw new FormatException(
                        $"Custom kernel value '{value.ToString(CultureInfo.InvariantCulture)}' is not -1, 0 or 1.");
                }
                template[r, c] = (int)value;
            }
        }
        return template;
    }

    /// <summary>OpenCV expects the template as a small int Mat (CV_32SC1).</summary>
    private static Mat ToKernel(int[,] template)
    {
        var kernel = new Mat(template.GetLength(0), template.GetLength(1), MatType.CV_32SC1);
        // A rectangular int[,] is one continuous block in memory, row by row - exactly the layout
        // SetArray copies into the Mat. Cast<int> flattens it in the same order.
        kernel.SetArray(template.Cast<int>().ToArray());
        return kernel;
    }
}
