using System.Globalization;
using OpenCvSharp;
using OpenCvSharp.XImgProc;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;

namespace VisionNodes.Core.Nodes.Morphology;

/// <summary>Thinning algorithm (both from OpenCV's ximgproc contrib module).</summary>
public enum ThinningMethod
{
    /// <summary>Zhang-Suen (1984): two alternating sub-iterations peel pixels from opposite sides.</summary>
    ZhangSuen,

    /// <summary>Guo-Hall (1989): different deletion rules; usually a slightly thinner, cleaner skeleton.</summary>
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
    /// <summary>Foreground pixels with no foreground neighbour.</summary>
    IsolatedPoints,

    /// <summary>Foreground pixels with exactly one foreground neighbour: the ends of skeleton lines.</summary>
    EndPoints,

    /// <summary>The template typed into "Custom kernel".</summary>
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

    /// <summary>Row by row, e.g. "-1 -1 -1  -1 1 1  -1 -1 -1" (a 3x3 template; any odd square size works).</summary>
    [Param("Custom kernel", Description = "Used with Pattern = Custom. Values row by row: 1 = foreground, -1 = background, 0 = any.")]
    public string CustomKernel
    {
        get => _customKernel;
        set => SetParameter(ref _customKernel, value);
    }
    private string _customKernel = "-1 -1 -1  -1 1 1  -1 -1 -1";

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

    private static int[,] IsolatedPointTemplate() => new[,]
    {
        { -1, -1, -1 },
        { -1,  1, -1 },
        { -1, -1, -1 }
    };

    /// <summary>Centre on, exactly one of the 8 neighbours on: one template per neighbour position.</summary>
    private static List<int[,]> EndPointTemplates()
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

    private static List<int[,]> WithRotations(int[,] template)
    {
        var templates = new List<int[,]> { template };
        for (int i = 0; i < 3; i++)
        {
            templates.Add(Rotate90(templates[^1]));
        }
        return templates;
    }

    /// <summary>Clockwise: element [r, c] moves to [c, n - 1 - r].</summary>
    private static int[,] Rotate90(int[,] template)
    {
        int n = template.GetLength(0);
        var rotated = new int[n, n];
        for (int r = 0; r < n; r++)
        {
            for (int c = 0; c < n; c++)
            {
                rotated[c, n - 1 - r] = template[r, c];
            }
        }
        return rotated;
    }

    /// <summary>
    /// Parses "1 0 -1 ..." into a square template. Separators: spaces, commas, semicolons, new lines.
    /// A bad value is a user error, so it throws with a readable message (shown on the node).
    /// </summary>
    internal static int[,] ParseKernel(string text)
    {
        string[] parts = (text ?? "").Split([' ', ',', ';', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        int size = (int)Math.Round(Math.Sqrt(parts.Length));
        if (parts.Length == 0 || size * size != parts.Length || size % 2 == 0)
        {
            throw new FormatException($"Custom kernel needs 9, 25, 49... values (an odd square), got {parts.Length}.");
        }

        var template = new int[size, size];
        for (int i = 0; i < parts.Length; i++)
        {
            // InvariantCulture: "-1" must parse the same way on every system language.
            if (!int.TryParse(parts[i], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int value) ||
                value is < -1 or > 1)
            {
                throw new FormatException($"Custom kernel value '{parts[i]}' is not -1, 0 or 1.");
            }
            template[i / size, i % size] = value;
        }
        return template;
    }

    /// <summary>OpenCV expects the template as a small int Mat (CV_32SC1).</summary>
    private static Mat ToKernel(int[,] template)
    {
        int n = template.GetLength(0);
        var kernel = new Mat(n, n, MatType.CV_32SC1);
        // A rectangular int[,] is one continuous block in memory, row by row - exactly the layout
        // SetArray copies into the Mat. Cast<int> flattens it in the same order.
        kernel.SetArray(template.Cast<int>().ToArray());
        return kernel;
    }
}
