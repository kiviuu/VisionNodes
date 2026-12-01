using System.ComponentModel;
using OpenCvSharp;
using VisionNodes.Core.Algorithms;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;

// "Intensity", not "Point": a namespace called Point would hide OpenCvSharp.Point in every file of
// VisionNodes.Core.Nodes.* ("'Point' is a namespace but is used like a type").
namespace VisionNodes.Core.Nodes.Intensity;

/// <summary>
/// A point operation: every output pixel depends ONLY on the same input pixel, out = f(in).
/// For 8-bit images f is applied through a lookup table (LUT).
/// </summary>
/// <remarks>
/// <para>
/// Why a table: an 8-bit pixel has only 256 possible values. So f is computed 256 times (here, in C#) and
/// OpenCV's LUT then just looks the answer up for every pixel - for a 12-megapixel photo that is 256
/// evaluations of Math.Pow instead of 36 million. A colour image gets the same table on every channel.
/// </para>
/// <para>
/// The base class holds what all these nodes share (ports, table, OpenCV call); a derived node only says
/// WHICH function. Abstract and without [Node], so the registry never offers it on its own.
/// </para>
/// </remarks>
public abstract class LookupTableNode : Node
{
    public const string InputPort = "in";
    public const string OutputPort = "out";

    protected LookupTableNode()
    {
        AddInput(InputPort, "Image", PortType.Image);
        // Follows the input: gray stays gray, colour stays colour. At most GrayImage: a mask that went
        // through a curve is in general no longer 0/255.
        AddOutput(OutputPort, "Result", PortType.GrayImage, typeFrom: [InputPort]);
    }

    /// <summary>
    /// The transfer function: output value (any double, rounded and clipped to 0..255 later) for an input
    /// value 0..255. Read the parameters HERE, once, and capture them in the returned function.
    /// </summary>
    protected abstract Func<int, double> CreateTransfer();

    protected internal sealed override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        Func<int, double> transfer = CreateTransfer();
        using Mat table = BuildTable(transfer);
        Cv2.LUT(inputs.GetImage(InputPort), table, outputs.CreateImage(OutputPort));
    }

    /// <summary>The 1 x 256 table OpenCV's LUT expects: entry i = the output for input value i.</summary>
    internal static Mat BuildTable(Func<int, double> transfer)
    {
        var values = new byte[256];
        for (int level = 0; level < values.Length; level++)
        {
            // AwayFromZero: 127.5 -> 128 (school rounding). .NET's default rounds halves to the EVEN number.
            double value = Math.Round(transfer(level), MidpointRounding.AwayFromZero);
            values[level] = (byte)Math.Clamp(value, 0, 255);
        }
        var table = new Mat(1, 256, MatType.CV_8UC1);
        table.SetArray(values);
        return table;
    }
}

[Node("point.brightness-contrast", "Brightness / contrast", Category = "Point operations",
    Description = "out = Contrast x (in - 128) + 128 + Brightness: a linear change of every pixel.")]
public sealed class BrightnessContrastNode : Node
{
    public const string InputPort = "in";
    public const string OutputPort = "out";

    public BrightnessContrastNode()
    {
        AddInput(InputPort, "Image", PortType.Image);
        AddOutput(OutputPort, "Result", PortType.GrayImage, typeFrom: [InputPort]);
    }

    [Param("Contrast", Min = 0, Max = 4, Description = "Slope: 1 = unchanged, > 1 more contrast, < 1 less, 0 = flat gray.")]
    public double Contrast { get => _contrast; set => SetParameter(ref _contrast, value); }
    private double _contrast = 1.5;

    [Param("Brightness", Min = -255, Max = 255, Description = "Added to every pixel: > 0 brighter, < 0 darker.")]
    public int Brightness { get => _brightness; set => SetParameter(ref _brightness, value); }
    private int _brightness;

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        double contrast = Contrast;
        if (!(contrast >= 0)) // also rejects NaN
        {
            throw new ArgumentOutOfRangeException(nameof(Contrast), contrast, "Contrast must not be negative.");
        }
        // ConvertTo(alpha, beta) computes alpha * in + beta with saturation (below 0 -> 0, above 255 -> 255) -
        // OpenCV's own linear point operation. The pivot 128 is moved into beta:
        // c * (in - 128) + 128 + b  =  c * in + (128 * (1 - c) + b)
        inputs.GetImage(InputPort).ConvertTo(outputs.CreateImage(OutputPort), -1, contrast, 128 * (1 - contrast) + Brightness);
    }
}

[Node("point.gamma", "Gamma correction", Category = "Point operations",
    Description = "out = 255 x (in / 255)^Gamma: brightens (Gamma < 1) or darkens (> 1) the mid-tones, black and white stay.")]
public sealed class GammaNode : LookupTableNode
{
    [Param("Gamma", Min = 0.1, Max = 10, Logarithmic = true, Description = "< 1 brighter mid-tones, 1 = unchanged, > 1 darker.")]
    public double Gamma { get => _gamma; set => SetParameter(ref _gamma, value); }
    private double _gamma = 0.5;

    protected override Func<int, double> CreateTransfer()
    {
        double gamma = Gamma;
        if (!(gamma > 0))
        {
            throw new ArgumentOutOfRangeException(nameof(Gamma), gamma, "Gamma must be greater than 0.");
        }
        return level => 255 * Math.Pow(level / 255.0, gamma);
    }
}

/// <summary>Which way the logarithmic transform goes.</summary>
public enum LogDirection
{
    [Description("out = c x ln(1 + in): stretches the dark values, squeezes the bright ones (shows detail in shadows, e.g. a Fourier spectrum).")]
    Log,

    [Description("out = e^(in / c) - 1, the inverse: squeezes the dark values, stretches the bright ones.")]
    Exponential
}

[Node("point.log", "Log transform", Category = "Point operations",
    Description = "Logarithm (or its inverse) of every pixel, scaled so that 0 stays 0 and 255 stays 255.")]
public sealed class LogTransformNode : LookupTableNode
{
    // c is chosen so that the brightest input maps to the brightest output: c * ln(1 + 255) = 255.
    private static readonly double Scale = 255 / Math.Log(256);

    [Param("Direction")]
    public LogDirection Direction { get => _direction; set => SetParameter(ref _direction, value); }
    private LogDirection _direction = LogDirection.Log;

    protected override Func<int, double> CreateTransfer() => Direction switch
    {
        LogDirection.Log => level => Scale * Math.Log(1 + level),
        LogDirection.Exponential => level => Math.Exp(level / Scale) - 1,
        _ => throw new ArgumentOutOfRangeException(nameof(Direction), Direction, null)
    };
}

[Node("point.curve", "Tone curve (LUT)", Category = "Point operations",
    Description = "Any point operation as a curve through typed points 'in:out'; straight lines in between.")]
public sealed class ToneCurveNode : LookupTableNode
{
    [Param("Points", Description = "Points 'in:out' (0..255), inputs growing, separated by commas or spaces. Default: an S-curve (more contrast).")]
    public string Points { get => _points; set => SetParameter(ref _points, value); }
    private string _points = "0:0, 64:40, 192:215, 255:255";

    protected override Func<int, double> CreateTransfer()
    {
        (int In, int Out)[] points = CurveText.Parse(Points, "Points");
        return level => CurveText.Evaluate(points, level);
    }
}

[Node("point.posterize", "Posterize", Category = "Point operations",
    Description = "Reduces the number of gray levels (per channel): flat areas with steps between them.")]
public sealed class PosterizeNode : LookupTableNode
{
    [Param("Levels", Min = 2, Max = 64, Description = "How many values remain per channel, spread evenly from 0 to 255.")]
    public int Levels { get => _levels; set => SetParameter(ref _levels, value); }
    private int _levels = 4;

    protected override Func<int, double> CreateTransfer()
    {
        int levels = Levels;
        ArgumentOutOfRangeException.ThrowIfLessThan(levels, 2, nameof(Levels));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(levels, 256, nameof(Levels));
        // 0..255 is cut into "levels" equally wide bands; every band gets one value, from 0 up to 255.
        // Integer division does the cutting: with 4 levels, 0..63 -> band 0, 64..127 -> band 1, ...
        return level => level * levels / 256 * 255.0 / (levels - 1);
    }
}

[Node("point.bit-plane", "Bit plane", Category = "Point operations",
    Description = "One bit of every pixel as a mask: bit 7 = the brightest half, bit 0 = odd values.")]
public sealed class BitPlaneNode : Node
{
    public const string InputPort = "in";
    public const string OutputPort = "out";

    public BitPlaneNode()
    {
        AddInput(InputPort, "Gray", PortType.GrayImage);
        AddOutput(OutputPort, "Mask", PortType.BinaryMask);
    }

    [Param("Bit", Min = 0, Max = 7, Description = "7 = most significant (worth 128), 0 = least significant (worth 1).")]
    public int Bit { get => _bit; set => SetParameter(ref _bit, value); }
    private int _bit = 7;

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        int bit = Bit;
        if (bit is < 0 or > 7)
        {
            throw new ArgumentOutOfRangeException(nameof(Bit), bit, "An 8-bit pixel has bits 0..7.");
        }
        // value AND 2^bit keeps only that bit (0 or 2^bit); "not 0" turns it into a 0/255 mask.
        using var masked = new Mat();
        Cv2.BitwiseAnd(inputs.GetImage(InputPort), Scalar.All(1 << bit), masked);
        Cv2.Compare(masked, Scalar.All(0), outputs.CreateImage(OutputPort), CmpTypes.NE);
    }
}
