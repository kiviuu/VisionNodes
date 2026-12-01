using OpenCvSharp;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;

namespace VisionNodes.Core.Nodes.Histogram;

/// <summary>Contrast operations based on the histogram.</summary>
public enum HistogramOperation
{
    /// <summary>
    /// Linear stretch: the darkest pixel becomes Low, the brightest High, everything in between is
    /// scaled proportionally. Keeps the SHAPE of the histogram, only spreads it out.
    /// </summary>
    Normalize,

    /// <summary>
    /// Histogram equalization: remaps intensities so that the cumulative histogram becomes a straight
    /// line, i.e. all intensities are used about equally often. Strong global contrast boost; amplifies
    /// noise in flat areas.
    /// </summary>
    Equalize,

    /// <summary>
    /// CLAHE (Contrast Limited Adaptive Histogram Equalization): equalization done separately in a grid
    /// of tiles (local contrast), with the histogram clipped at "Clip limit" so noise is not blown up.
    /// Tiles are blended smoothly, so no grid is visible.
    /// </summary>
    Clahe
}

[Node("histogram.adjust", "Histogram adjust", Category = "Histogram",
    Description = "Contrast through the histogram: normalize (stretch), equalize, or CLAHE (adaptive).")]
public sealed class HistogramAdjustNode : Node
{
    public const string InputPort = "in";
    public const string OutputPort = "out";

    public HistogramAdjustNode()
    {
        // Gray in, gray out, so it fits between "Grayscale" and thresholding. (EqualizeHist and CLAHE
        // work on one channel anyway; colour images would be equalized on their luminance.)
        AddInput(InputPort, "Gray", PortType.GrayImage);
        AddOutput(OutputPort, "Gray", PortType.GrayImage);
    }

    [Param("Operation")]
    public HistogramOperation Operation
    {
        get => _operation;
        set => SetParameter(ref _operation, value);
    }
    private HistogramOperation _operation = HistogramOperation.Equalize;

    [Param("Low", Min = 0, Max = 255, Description = "Normalize: the darkest pixel becomes this value.")]
    public int Low
    {
        get => _low;
        set => SetParameter(ref _low, value);
    }
    private int _low;

    [Param("High", Min = 0, Max = 255, Description = "Normalize: the brightest pixel becomes this value.")]
    public int High
    {
        get => _high;
        set => SetParameter(ref _high, value);
    }
    private int _high = 255;

    [Param("Clip limit", Min = 0.5, Max = 40, Logarithmic = true,
        Description = "CLAHE: how much contrast may be amplified. Lower = less noise, weaker effect.")]
    public double ClipLimit
    {
        get => _clipLimit;
        set => SetParameter(ref _clipLimit, value);
    }
    private double _clipLimit = 2;

    [Param("Tiles", Min = 1, Max = 32, Description = "CLAHE: the image is split into Tiles x Tiles regions.")]
    public int Tiles
    {
        get => _tiles;
        set => SetParameter(ref _tiles, value);
    }
    private int _tiles = 8;

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        Mat source = inputs.GetImage(InputPort);
        Mat result = outputs.CreateImage(OutputPort);

        switch (Operation)
        {
            case HistogramOperation.Normalize:
                // Low and High are two independent sliders, so Low > High is easy to set by accident.
                // Instead of failing, treat them as the two ends of the target range: every slider
                // position is valid and the node never turns red because of it.
                int low = Math.Min(Low, High), high = Math.Max(Low, High);
                // NormTypes.MinMax: map [min, max] of the image linearly onto [low, high].
                Cv2.Normalize(source, result, low, high, NormTypes.MinMax);
                break;

            case HistogramOperation.Equalize:
                Cv2.EqualizeHist(source, result);
                break;

            case HistogramOperation.Clahe:
                int tiles = Tiles;
                ArgumentOutOfRangeException.ThrowIfLessThan(tiles, 1, nameof(Tiles));
                // CLAHE is an OpenCV "Algorithm" object holding native state: dispose it.
                using (CLAHE clahe = Cv2.CreateCLAHE(ClipLimit, new Size(tiles, tiles)))
                {
                    clahe.Apply(source, result);
                }
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(Operation), Operation, null);
        }
    }
}

[Node("histogram.plot", "Histogram plot", Category = "Histogram",
    Description = "Draws the histogram of an image: one curve for gray, blue/green/red curves for colour.")]
public sealed class HistogramPlotNode : Node
{
    public const string InputPort = "in";
    public const string OutputPort = "out";

    private const int Width = 512;  // 2 pixels per intensity level
    private const int Height = 240;

    public HistogramPlotNode()
    {
        AddInput(InputPort, "Image", PortType.Image);
        AddOutput(OutputPort, "Plot", PortType.Image);
    }

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        Mat source = inputs.GetImage(InputPort);
        int channels = source.Channels();

        // One 256-bin histogram per channel. CalcHist takes an array of images and channel indices,
        // and returns the counts as a 256 x 1 float Mat.
        var histograms = new float[channels][];
        using (var noMask = new Mat())
        using (var histogram = new Mat())
        {
            for (int c = 0; c < channels; c++)
            {
                Cv2.CalcHist([source], [c], noMask, histogram, 1, [256], [new Rangef(0, 256)]);
                histogram.GetArray(out histograms[c]);
            }
        }

        // One common vertical scale for all curves, so channels can be compared with each other.
        float max = Math.Max(1, histograms.Max(h => h.Max()));

        Mat plot = outputs.CreateImage(OutputPort);
        plot.Create(Height, Width, MatType.CV_8UC3);
        plot.SetTo(new Scalar(32, 32, 32)); // dark background (BGR)

        // OpenCV stores colour as B, G, R - so channel 0 is drawn blue, 1 green, 2 red.
        Scalar[] colors = channels == 1
            ? [new Scalar(230, 230, 230)]
            : [new Scalar(255, 120, 60), new Scalar(80, 220, 80), new Scalar(60, 80, 255)];

        for (int c = 0; c < channels && c < colors.Length; c++)
        {
            float[] counts = histograms[c];
            var points = new Point[256];
            for (int i = 0; i < 256; i++)
            {
                // y grows downwards in images, so a high count is a SMALL y.
                int y = Height - 1 - (int)(counts[i] / max * (Height - 10));
                points[i] = new Point(i * Width / 256, y);
            }
            Cv2.Polylines(plot, [points], isClosed: false, colors[c], thickness: 1, LineTypes.AntiAlias);
        }
    }
}
