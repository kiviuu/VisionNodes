using OpenCvSharp;
using VisionNodes.Core.Algorithms;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.Frequency;

namespace VisionNodes.Core.Tests.Nodes;

/// <summary>
/// The frequency domain nodes on a picture whose spectrum is known exactly: a flat gray with vertical stripes of
/// one frequency. Its spectrum is three dots - the mean in the centre and the stripes' frequency on both sides.
/// </summary>
public class FrequencyNodesTests
{
    private const int Width = 64, Height = 48;
    private const int Cycles = 8; // stripes across the width -> dots at the centre +- 8 columns

    /// <summary>128 + 60 cos(2 pi * 8 x / 64): eight stripes, an exact frequency of the DFT.</summary>
    private static Mat Stripes()
    {
        var values = new byte[Width * Height];
        for (int y = 0; y < Height; y++)
        {
            for (int x = 0; x < Width; x++)
            {
                values[y * Width + x] = (byte)Math.Round(128 + 60 * Math.Cos(2 * Math.PI * Cycles * x / Width));
            }
        }
        return NodeHarness.GrayFrom(Height, Width, values);
    }

    /// <summary>Standard deviation of the pixels: about 42 for the stripes, near 0 when they are gone.</summary>
    private static double Spread(Mat image)
    {
        Cv2.MeanStdDev(image, out Scalar _, out Scalar deviation);
        return deviation.Val0;
    }

    [Fact]
    public void Spectrum_OfStripes_IsThreeDots_CentreAndBothSides()
    {
        using Mat stripes = Stripes();
        var node = new SpectrumNode { Logarithmic = false };
        using EvaluationCache cache = NodeHarness.Run(node, stripes, PortType.GrayImage);

        Mat magnitude = cache.GetImage(node.Id, SpectrumNode.MagnitudePort)!;
        Assert.Equal((Width, Height), (magnitude.Width, magnitude.Height)); // the image's size: points map 1:1
        // Linear: scaled to the strongest frequency besides the mean - the stripes' two dots are white, and the mean
        // (four times stronger) is clipped to white too. Scaled to the mean, the dots would be only about 60.
        Assert.Equal(255, magnitude.At<byte>(Height / 2, Width / 2));
        Assert.Equal(255, magnitude.At<byte>(Height / 2, Width / 2 + Cycles));
        Assert.Equal(255, magnitude.At<byte>(Height / 2, Width / 2 - Cycles));
        // Nothing else bright: only faint traces of the rounding of the cosine to whole gray levels.
        using var bright = new Mat();
        Cv2.Threshold(magnitude, bright, 127, 255, ThresholdTypes.Binary);
        Assert.Equal(3, Cv2.CountNonZero(bright));
    }

    [Fact]
    public void LowPass_BelowTheStripes_LeavesTheFlatGray()
    {
        using Mat stripes = Stripes();
        var node = new FrequencyFilterNode { Cutoff = 4, Shape = FilterShape.Ideal };
        using EvaluationCache cache = NodeHarness.Run(node, stripes, PortType.GrayImage);

        Mat result = cache.GetImage(node.Id, FrequencyFilterNode.OutputPort)!;
        Assert.True(Spread(result) < 1, $"spread {Spread(result)}");
        Assert.Equal(128, Cv2.Mean(result).Val0, 0.5); // the mean survives a low-pass
    }

    [Fact]
    public void HighPass_KeepsTheStripes_WithoutTheMean_StretchedByDefault()
    {
        using Mat stripes = Stripes();
        // Result left at Auto: a high-pass result lies around 0, so Auto stretches it (Clip would keep only the
        // positive half - a dark picture with bright edges).
        var node = new FrequencyFilterNode { Pass = FrequencyPass.HighPass, Cutoff = 4, Shape = FilterShape.Ideal };
        Assert.Equal(ResultScaling.Stretch, node.EffectiveScaling);
        using EvaluationCache cache = NodeHarness.Run(node, stripes, PortType.GrayImage);

        Mat result = cache.GetImage(node.Id, FrequencyFilterNode.OutputPort)!;
        Assert.True(Spread(result) > 80, $"spread {Spread(result)}"); // -60..60 stretched to 0..255
    }

    [Fact]
    public void BandStop_OnTheStripes_RemovesThem()
    {
        using Mat stripes = Stripes();
        var node = new FrequencyFilterNode
        {
            Pass = FrequencyPass.BandStop, Shape = FilterShape.Butterworth, Cutoff = Cycles, Bandwidth = 2, Order = 4
        };
        using EvaluationCache cache = NodeHarness.Run(node, stripes, PortType.GrayImage);

        Assert.True(Spread(cache.GetImage(node.Id, FrequencyFilterNode.OutputPort)!) < 1);
    }

    [Fact]
    public void Filter_ShowsItsTransferFunction_WhiteWhereItLetsThrough()
    {
        using Mat stripes = Stripes();
        var node = new FrequencyFilterNode { Cutoff = 10, Shape = FilterShape.Ideal };
        using EvaluationCache cache = NodeHarness.Run(node, stripes, PortType.GrayImage);

        Mat transfer = cache.GetImage(node.Id, FrequencyFilterNode.TransferPort)!;
        Assert.Equal(255, transfer.At<byte>(Height / 2, Width / 2)); // the centre: low frequencies pass
        Assert.Equal(0, transfer.At<byte>(0, 0)); // the corner: the highest ones do not
    }

    [Fact]
    public void Notch_OnOnePeak_RemovesTheStripes_AndItsMirrorToo()
    {
        using Mat stripes = Stripes();
        // Only the RIGHT dot is picked; the left one (its mirror) must go as well.
        var node = new NotchFilterNode { Points = $"{Width / 2 + Cycles},{Height / 2}", Radius = 2 };
        using EvaluationCache cache = NodeHarness.Run(node, stripes, PortType.GrayImage);

        Mat result = cache.GetImage(node.Id, NotchFilterNode.OutputPort)!;
        Assert.True(Spread(result) < 1, $"spread {Spread(result)}");
        // Butterworth's soft edges reach the centre a little (2 notches x 0.4 %): the mean drops by about 1.
        Assert.Equal(128, Cv2.Mean(result).Val0, 1.5);

        Mat notches = cache.GetImage(node.Id, NotchFilterNode.NotchesPort)!;
        Assert.Equal(255, notches.At<byte>(Height / 2, Width / 2 + Cycles));
        Assert.Equal(255, notches.At<byte>(Height / 2, Width / 2 - Cycles));
        Assert.Equal(0, notches.At<byte>(Height / 2, Width / 2)); // the mean is left alone
    }

    [Fact]
    public void Notch_WithoutPoints_ChangesNothing()
    {
        using Mat stripes = Stripes();
        var node = new NotchFilterNode();
        using EvaluationCache cache = NodeHarness.Run(node, stripes, PortType.GrayImage);

        Mat result = cache.GetImage(node.Id, NotchFilterNode.OutputPort)!;
        using var difference = new Mat();
        Cv2.Absdiff(result, stripes, difference);
        Cv2.MinMaxLoc(difference, out double _, out double largest);
        Assert.True(largest <= 1, $"largest difference {largest}"); // only float rounding
        Assert.Equal(0, Cv2.CountNonZero(cache.GetImage(node.Id, NotchFilterNode.NotchesPort)!));
    }

    [Fact]
    public void Notch_PointOutsideTheSpectrum_SaysSo()
    {
        using Mat stripes = Stripes();
        var node = new NotchFilterNode { Points = "70,10" };
        using EvaluationCache cache = NodeHarness.RunUnchecked(node, ("in", stripes, PortType.GrayImage));

        NodeOutcome outcome = cache.GetOutcome(node.Id)!;
        Assert.Equal(NodeStatus.Failed, outcome.Status);
        Assert.Contains("outside the spectrum", outcome.Message);
    }

    [Fact]
    public void Colour_StaysColour_EveryChannelFiltered()
    {
        using Mat gray = Stripes();
        using var colour = new Mat();
        Cv2.Merge([gray, gray, gray], colour);
        var node = new FrequencyFilterNode { Cutoff = 4, Shape = FilterShape.Ideal };
        using EvaluationCache cache = NodeHarness.Run(node, colour, PortType.Image);

        Mat result = cache.GetImage(node.Id, FrequencyFilterNode.OutputPort)!;
        Assert.Equal(3, result.Channels());
        Assert.True(Spread(result) < 1);
    }

    [Fact]
    public void Shift_IsNumpysFftshift_AlsoForOddSizes()
    {
        // 5 values: fftshift moves index 0 to index 2 (5 / 2); ifftshift moves it back.
        using var row = new Mat(1, 5, MatType.CV_32F);
        row.SetArray(new float[] { 0, 1, 2, 3, 4 });
        using Mat shifted = FrequencyDomain.Shift(row, inverse: false);
        shifted.GetArray(out float[] forward);
        Assert.Equal(new float[] { 3, 4, 0, 1, 2 }, forward); // numpy.fft.fftshift([0, 1, 2, 3, 4])
        using Mat back = FrequencyDomain.Shift(shifted, inverse: true);
        back.GetArray(out float[] restored);
        Assert.Equal(new float[] { 0, 1, 2, 3, 4 }, restored);
    }
}
