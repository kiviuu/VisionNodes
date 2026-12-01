using System.ComponentModel;
using OpenCvSharp;
using VisionNodes.Core.Algorithms;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;

namespace VisionNodes.Core.Nodes.Color;

/// <summary>Colour spaces (8-bit versions as OpenCV stores them).</summary>
public enum ColorSpace
{
    [Description("Hue (0..179 = 0..358 degrees), saturation, value. Separates WHICH colour from how bright it is.")]
    Hsv,

    [Description("Hue, lightness, saturation (hue 0..179). Like HSV with a different brightness axis.")]
    Hls,

    [Description("CIE L*a*b*: L = lightness, a = green-red, b = blue-yellow (both centred at 128). Close to human perception.")]
    Lab,

    [Description("Luma Y plus two colour differences Cr, Cb (as in JPEG). Y is almost the gray image.")]
    YCrCb,

    [Description("The same colours with red and blue swapped - the channel order most other programs use.")]
    Rgb
}

/// <summary>Into the colour space, or from it back to the BGR order OpenCV displays.</summary>
public enum ColorDirection
{
    [Description("BGR -> the chosen space. The preview shows the channels as if they were B, G, R (false colours).")]
    ToSpace,

    [Description("The chosen space -> BGR, e.g. after changing a channel with Split and Merge.")]
    BackToBgr
}

internal static class ColorSpaces
{
    public static ColorConversionCodes Code(ColorSpace space, ColorDirection direction) => (space, direction) switch
    {
        (ColorSpace.Hsv, ColorDirection.ToSpace) => ColorConversionCodes.BGR2HSV,
        (ColorSpace.Hsv, ColorDirection.BackToBgr) => ColorConversionCodes.HSV2BGR,
        (ColorSpace.Hls, ColorDirection.ToSpace) => ColorConversionCodes.BGR2HLS,
        (ColorSpace.Hls, ColorDirection.BackToBgr) => ColorConversionCodes.HLS2BGR,
        (ColorSpace.Lab, ColorDirection.ToSpace) => ColorConversionCodes.BGR2Lab,
        (ColorSpace.Lab, ColorDirection.BackToBgr) => ColorConversionCodes.Lab2BGR,
        (ColorSpace.YCrCb, ColorDirection.ToSpace) => ColorConversionCodes.BGR2YCrCb,
        (ColorSpace.YCrCb, ColorDirection.BackToBgr) => ColorConversionCodes.YCrCb2BGR,
        (ColorSpace.Rgb, _) => ColorConversionCodes.BGR2RGB, // swapping is its own inverse
        _ => throw new ArgumentOutOfRangeException(nameof(space), space, null)
    };

    /// <summary>A 3-channel version of any input (gray -> BGR, BGRA -> BGR); the caller disposes it if not null.</summary>
    public static Mat Bgr(Mat source, out Mat? converted) => InputMatching.WithChannels(source, 3, out converted);
}

[Node("color.space", "Color space", Category = "Color",
    Description = "Converts between BGR and HSV, HLS, Lab, YCrCb or RGB.")]
public sealed class ColorSpaceNode : Node
{
    public const string InputPort = "in";
    public const string OutputPort = "out";

    public ColorSpaceNode()
    {
        AddInput(InputPort, "Image", PortType.Image);
        AddOutput(OutputPort, "Image", PortType.Image);
    }

    [Param("Space")]
    public ColorSpace Space
    {
        get => _space;
        set => SetParameter(ref _space, value);
    }
    private ColorSpace _space = ColorSpace.Hsv;

    [Param("Direction")]
    public ColorDirection Direction
    {
        get => _direction;
        set => SetParameter(ref _direction, value);
    }
    private ColorDirection _direction = ColorDirection.ToSpace;

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        Mat bgr = ColorSpaces.Bgr(inputs.GetImage(InputPort), out Mat? converted);
        using (converted)
        {
            Cv2.CvtColor(bgr, outputs.CreateImage(OutputPort), ColorSpaces.Code(Space, Direction));
        }
    }
}

[Node("color.split", "Split channels", Category = "Color",
    Description = "Separates the three channels of a colour image into three gray images (B, G, R - or H, S, V after Color space).")]
public sealed class SplitChannelsNode : Node
{
    public const string InputPort = "in";
    public static readonly string[] OutputPorts = ["c1", "c2", "c3"];

    public SplitChannelsNode()
    {
        AddInput(InputPort, "Image", PortType.Image);
        // The names show the usual meaning: OpenCV's BGR order, or the first letters of other spaces.
        AddOutput(OutputPorts[0], "1 (B / H / L)", PortType.GrayImage);
        AddOutput(OutputPorts[1], "2 (G / S / a)", PortType.GrayImage);
        AddOutput(OutputPorts[2], "3 (R / V / b)", PortType.GrayImage);
    }

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        Mat bgr = ColorSpaces.Bgr(inputs.GetImage(InputPort), out Mat? converted);
        using (converted)
        {
            // Split creates one NEW Mat per channel; each is handed over to the evaluator with SetImage.
            Mat[] channels = Cv2.Split(bgr);
            for (int i = 0; i < channels.Length; i++)
            {
                if (i < OutputPorts.Length)
                {
                    outputs.SetImage(OutputPorts[i], channels[i]);
                }
                else
                {
                    channels[i].Dispose(); // cannot happen for 3 channels; never leak native memory
                }
            }
        }
    }
}

[Node("color.merge", "Merge channels", Category = "Color",
    Description = "Joins three gray images into one colour image: 1 = B, 2 = G, 3 = R (or H, S, V for Color space -> BGR).")]
public sealed class MergeChannelsNode : Node
{
    public static readonly string[] InputPorts = ["c1", "c2", "c3"];
    public const string OutputPort = "out";

    public MergeChannelsNode()
    {
        AddInput(InputPorts[0], "1 (B / H / L)", PortType.GrayImage);
        AddInput(InputPorts[1], "2 (G / S / a)", PortType.GrayImage);
        AddInput(InputPorts[2], "3 (R / V / b)", PortType.GrayImage);
        AddOutput(OutputPort, "Image", PortType.Image);
    }

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        Mat[] channels = InputPorts.Select(inputs.GetImage).ToArray();
        InputMatching.RequireSameSize(channels[0], "1", channels[1], "2");
        InputMatching.RequireSameSize(channels[0], "1", channels[2], "3");
        Cv2.Merge(channels, outputs.CreateImage(OutputPort));
    }
}

[Node("color.threshold", "Color threshold", Category = "Color",
    Description = "Mask of the pixels whose three channels lie in the given ranges - e.g. 'all red pixels' in HSV.")]
public sealed class ColorThresholdNode : Node
{
    public const string InputPort = "in";
    public const string OutputPort = "out";

    public ColorThresholdNode()
    {
        AddInput(InputPort, "Image", PortType.Image);
        AddOutput(OutputPort, "Mask", PortType.BinaryMask);
    }

    [Param("Space", Description = "In which colour space the ranges are given (Rgb = plain R, G, B).")]
    public ColorSpace Space
    {
        get => _space;
        set => SetParameter(ref _space, value);
    }
    private ColorSpace _space = ColorSpace.Hsv;

    // Ranges per channel. HSV/HLS hue is 0..179 in OpenCV (degrees / 2), everything else 0..255.
    [Param("Channel 1 min", Min = 0, Max = 255, Description = "HSV: hue. A min above the max wraps around (red: 170 .. 10).")]
    public int Min1 { get => _min1; set => SetParameter(ref _min1, value); }
    private int _min1;

    [Param("Channel 1 max", Min = 0, Max = 255)]
    public int Max1 { get => _max1; set => SetParameter(ref _max1, value); }
    private int _max1 = 179;

    [Param("Channel 2 min", Min = 0, Max = 255, Description = "HSV: saturation - raise it to ignore grayish pixels.")]
    public int Min2 { get => _min2; set => SetParameter(ref _min2, value); }
    private int _min2 = 80;

    [Param("Channel 2 max", Min = 0, Max = 255)]
    public int Max2 { get => _max2; set => SetParameter(ref _max2, value); }
    private int _max2 = 255;

    [Param("Channel 3 min", Min = 0, Max = 255, Description = "HSV: value (brightness) - raise it to ignore dark pixels.")]
    public int Min3 { get => _min3; set => SetParameter(ref _min3, value); }
    private int _min3 = 50;

    [Param("Channel 3 max", Min = 0, Max = 255)]
    public int Max3 { get => _max3; set => SetParameter(ref _max3, value); }
    private int _max3 = 255;

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        ColorSpace space = Space;
        Mat bgr = ColorSpaces.Bgr(inputs.GetImage(InputPort), out Mat? converted);
        using Mat? ownedBgr = converted;
        using var colours = new Mat();
        Cv2.CvtColor(bgr, colours, ColorSpaces.Code(space, ColorDirection.ToSpace));

        // Channels 2 and 3: a reversed range is simply a range (as in Canny and Histogram adjust).
        (int min2, int max2) = (Math.Min(Min2, Max2), Math.Max(Min2, Max2));
        (int min3, int max3) = (Math.Min(Min3, Max3), Math.Max(Min3, Max3));
        int min1 = Min1, max1 = Max1;
        Mat mask = outputs.CreateImage(OutputPort);

        bool hue = space is ColorSpace.Hsv or ColorSpace.Hls;
        if (hue && min1 > max1)
        {
            // Hue is an ANGLE: red sits at both ends (around 0 and around 179). "170 .. 10" means
            // [170, 179] OR [0, 10] - two InRange calls joined with OR.
            using var upper = new Mat();
            Cv2.InRange(colours, new Scalar(min1, min2, min3), new Scalar(179, max2, max3), upper);
            Cv2.InRange(colours, new Scalar(0, min2, min3), new Scalar(max1, max2, max3), mask);
            Cv2.BitwiseOr(mask, upper, mask);
        }
        else
        {
            (min1, max1) = (Math.Min(min1, max1), Math.Max(min1, max1));
            // InRange: 255 where EVERY channel is inside its [min, max] (both ends included), else 0.
            Cv2.InRange(colours, new Scalar(min1, min2, min3), new Scalar(max1, max2, max3), mask);
        }
    }
}
