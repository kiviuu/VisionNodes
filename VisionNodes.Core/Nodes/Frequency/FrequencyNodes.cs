using OpenCvSharp;
using VisionNodes.Core.Algorithms;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;

namespace VisionNodes.Core.Nodes.Frequency;

[Node("frequency.spectrum", "FFT spectrum", Category = "Frequency domain",
    Description = "The image's Fourier spectrum: how strong every frequency is (magnitude) and where (phase), centred.")]
public sealed class SpectrumNode : Node
{
    public const string InputPort = "in";
    public const string MagnitudePort = "magnitude";
    public const string PhasePort = "phase";

    public SpectrumNode()
    {
        AddInput(InputPort, "Image", PortType.Image);
        AddOutput(MagnitudePort, "Magnitude", PortType.GrayImage);
        AddOutput(PhasePort, "Phase", PortType.GrayImage);
    }

    [Param("Logarithmic", Description = "log(1 + |F|): shows the weak frequencies too. Off: |F| itself, scaled to the strongest frequency besides the mean (the centre, thousands of times stronger, is just white) - only the few strongest ones show.")]
    public bool Logarithmic { get => _logarithmic; set => SetParameter(ref _logarithmic, value); }
    private bool _logarithmic = true;

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        bool logarithmic = Logarithmic;
        // One spectrum for the picture: of the gray version (a colour image has one per channel, all alike in shape).
        Mat gray = FrequencyDomain.Gray(inputs.GetImage(InputPort), out Mat? converted);
        using Mat? ownedGray = converted;
        using Mat spectrum = FrequencyDomain.Spectrum(gray);
        FrequencyDomain.MagnitudeImage(spectrum, outputs.CreateImage(MagnitudePort), logarithmic);
        FrequencyDomain.PhaseImage(spectrum, outputs.CreateImage(PhasePort));
    }
}

[Node("frequency.filter", "Frequency filter", Category = "Frequency domain",
    Description = "Low-, high-, band-pass or band-stop filter in the frequency domain (ideal, Gaussian or Butterworth).")]
public sealed class FrequencyFilterNode : Node
{
    public const string InputPort = "in";
    public const string OutputPort = "out";
    public const string SpectrumPort = "spectrum";
    public const string TransferPort = "transfer";

    public FrequencyFilterNode()
    {
        AddInput(InputPort, "Image", PortType.Image);
        // Like Gaussian blur: colour in -> colour out; a filtered MASK has values in between, so it becomes gray.
        AddOutput(OutputPort, "Result", PortType.GrayImage, typeFrom: [InputPort]);
        AddOutput(SpectrumPort, "Spectrum", PortType.GrayImage);
        AddOutput(TransferPort, "Filter", PortType.GrayImage);
    }

    [Param("Pass")]
    public FrequencyPass Pass { get => _pass; set => SetParameter(ref _pass, value); }
    private FrequencyPass _pass = FrequencyPass.LowPass;

    [Param("Shape")]
    public FilterShape Shape { get => _shape; set => SetParameter(ref _shape, value); }
    private FilterShape _shape = FilterShape.Gaussian;

    [Param("Cutoff", Min = 1, Max = 500, Logarithmic = true,
        Description = "D0: the distance from the centre of the spectrum, in its pixels, where the filter changes (band: the middle of the ring). Small = only the slowest changes.")]
    public double Cutoff { get => _cutoff; set => SetParameter(ref _cutoff, value); }
    private double _cutoff = 30;

    [Param("Bandwidth", Min = 1, Max = 200, Description = "W: the width of the ring - band-pass and band-stop only.")]
    public double Bandwidth { get => _bandwidth; set => SetParameter(ref _bandwidth, value); }
    private double _bandwidth = 10;

    [Param("Order", Min = 1, Max = 10, Description = "n: how sharp the Butterworth edge is - Butterworth only.")]
    public int Order { get => _order; set => SetParameter(ref _order, value); }
    private int _order = 2;

    [Param("Result")]
    public ResultScaling Scaling { get => _scaling; set => SetParameter(ref _scaling, value); }
    private ResultScaling _scaling = ResultScaling.Auto;

    /// <summary>Auto resolved: high-pass and band-pass remove the mean, half of their result is negative.</summary>
    public ResultScaling EffectiveScaling => Scaling != ResultScaling.Auto ? Scaling
        : Pass is FrequencyPass.HighPass or FrequencyPass.BandPass ? ResultScaling.Stretch : ResultScaling.Clip;

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        double cutoff = Cutoff, bandwidth = Bandwidth;
        int order = Order;
        if (!double.IsFinite(cutoff) || cutoff <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(Cutoff), cutoff, "Cutoff must be greater than 0.");
        }
        if (!double.IsFinite(bandwidth) || bandwidth <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(Bandwidth), bandwidth, "Bandwidth must be greater than 0.");
        }
        ArgumentOutOfRangeException.ThrowIfLessThan(order, 1, nameof(Order));

        Mat image = inputs.GetImage(InputPort);
        using Mat transfer = FrequencyDomain.Transfer(image.Size(), Pass, Shape, cutoff, bandwidth, order);
        cancellationToken.ThrowIfCancellationRequested();
        FrequencyDomain.ToImage(FrequencyDomain.Apply(image, transfer), EffectiveScaling, outputs.CreateImage(OutputPort));
        FrequencyDomain.FilteredSpectrumImage(image, transfer, outputs.CreateImage(SpectrumPort));
        // H itself: white = let through, black = removed (centred like the spectrum).
        transfer.ConvertTo(outputs.CreateImage(TransferPort), MatType.CV_8U, 255);
    }
}

[Node("frequency.notch", "Notch filter", Category = "Frequency domain",
    Description = "Removes periodic noise (stripes, a raster, mains hum): click its bright peaks on the spectrum.")]
// The points are clicked on the node's OWN spectrum output (not on its input): the peaks are only visible there.
// The removed spots are drawn over it in orange - Ctrl + click on one removes it again.
[PickOnImage(nameof(Points), Output = SpectrumPort, Overlay = NotchesPort)]
public sealed class NotchFilterNode : Node
{
    public const string InputPort = "in";
    public const string OutputPort = "out";
    public const string SpectrumPort = "spectrum";
    public const string NotchesPort = "notches";

    public NotchFilterNode()
    {
        AddInput(InputPort, "Image", PortType.Image);
        AddOutput(OutputPort, "Result", PortType.GrayImage, typeFrom: [InputPort]);
        AddOutput(SpectrumPort, "Spectrum", PortType.GrayImage);
        AddOutput(NotchesPort, "Notches", PortType.BinaryMask);
    }

    [Param("Points", Description = "Peaks of the spectrum 'x,y' separated by ';' - click them on the spectrum in the preview (Pick): click = only this one, Shift + click = add, Ctrl + click on an orange spot = remove it. Each one's mirror image through the centre is removed too.")]
    public string Points { get => _points; set => SetParameter(ref _points, value); }
    private string _points = "";

    [Param("Radius", Min = 1, Max = 50, Description = "Size of every removed spot, in spectrum pixels. Just covering the peak: bigger also removes real detail.")]
    public double Radius { get => _radius; set => SetParameter(ref _radius, value); }
    private double _radius = 5;

    [Param("Shape")]
    public FilterShape Shape { get => _shape; set => SetParameter(ref _shape, value); }
    private FilterShape _shape = FilterShape.Butterworth;

    [Param("Order", Min = 1, Max = 10, Description = "n: how sharp the Butterworth edge is - Butterworth only.")]
    public int Order { get => _order; set => SetParameter(ref _order, value); }
    private int _order = 2;

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        double radius = Radius;
        int order = Order;
        if (!double.IsFinite(radius) || radius <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(Radius), radius, "Radius must be greater than 0.");
        }
        ArgumentOutOfRangeException.ThrowIfLessThan(order, 1, nameof(Order));
        List<(int X, int Y)> points = PointListText.Parse(Points, "Points");

        Mat image = inputs.GetImage(InputPort);
        foreach ((int x, int y) in points)
        {
            if (x < 0 || y < 0 || x >= image.Width || y >= image.Height)
            {
                throw new InvalidOperationException(
                    $"The point ({x}, {y}) lies outside the spectrum ({image.Width} x {image.Height}).");
            }
        }
        // No point yet: the filter lets everything through - the spectrum shows where to click.
        using Mat transfer = FrequencyDomain.Notch(image.Size(), points, Shape, radius, order);
        cancellationToken.ThrowIfCancellationRequested();
        FrequencyDomain.ToImage(FrequencyDomain.Apply(image, transfer), ResultScaling.Clip, outputs.CreateImage(OutputPort));
        FrequencyDomain.FilteredSpectrumImage(image, transfer, outputs.CreateImage(SpectrumPort));
        // The removed spots: where less than half gets through (0 / 255, a float image -> 8 bits without change).
        using var removed = new Mat();
        Cv2.Threshold(transfer, removed, 0.5, 255, ThresholdTypes.BinaryInv);
        removed.ConvertTo(outputs.CreateImage(NotchesPort), MatType.CV_8U);
    }
}
