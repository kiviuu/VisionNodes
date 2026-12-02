using OpenCvSharp;
using OpenCvSharp.Quality;
using VisionNodes.Core.Algorithms;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;

namespace VisionNodes.Core.Nodes.Analysis;

/// <summary>
/// Compares two images of the same size: how much and where they differ, as numbers (PSNR, SSIM, MSE, the
/// largest difference, the share of changed pixels) and as a difference image. The editor can also show the
/// two inputs live in a comparison window.
/// </summary>
[Node("analysis.compare", "Compare", Category = "Analysis",
    Description = "How much two images differ: PSNR, SSIM, MSE, largest difference, changed pixels, and |A - B|. Open the comparison window to see both.")]
public sealed class CompareNode : Node
{
    public const string InputA = "a";
    public const string InputB = "b";
    public const string DifferencePort = "diff";
    public const string PsnrPort = "psnr";
    public const string SsimPort = "ssim";
    public const string MsePort = "mse";
    public const string MaxPort = "max";
    public const string ChangedPort = "changed";

    public CompareNode()
    {
        // A = the reference (e.g. the clean image), B = what is compared with it (e.g. the denoised one).
        AddInput(InputA, "A (reference)", PortType.Image);
        AddInput(InputB, "B", PortType.Image);
        // |A - B| follows both inputs like Arithmetic: gray + gray -> gray, anything with colour -> colour.
        AddOutput(DifferencePort, "Difference", PortType.GrayImage, typeFrom: [InputA, InputB]);
        AddOutput(PsnrPort, "PSNR (dB)", PortType.Number);
        AddOutput(SsimPort, "SSIM", PortType.Number);
        AddOutput(MsePort, "MSE", PortType.Number);
        AddOutput(MaxPort, "Max difference", PortType.Number);
        AddOutput(ChangedPort, "Changed %", PortType.Number);
    }

    [Param("Tolerance", Min = 0, Max = 255,
        Description = "Changed %: a pixel counts as changed when it differs by MORE than this (in any channel). 0 = every difference counts.")]
    public int Tolerance { get => _tolerance; set => SetParameter(ref _tolerance, value); }
    private int _tolerance;

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        int tolerance = Tolerance;
        ArgumentOutOfRangeException.ThrowIfNegative(tolerance, nameof(Tolerance));
        Mat a = inputs.GetImage(InputA);
        Mat b = inputs.GetImage(InputB);
        InputMatching.RequireSameSize(a, "A", b, "B");

        // The same number of channels for both: the wider format wins (a gray one is converted up), so a
        // gray and a colour version of one photo can be compared too.
        int channels = Math.Max(a.Channels(), b.Channels());
        Mat left = InputMatching.WithChannels(a, channels, out Mat? convertedA);
        using Mat? ownedA = convertedA;
        Mat right = InputMatching.WithChannels(b, channels, out Mat? convertedB);
        using Mat? ownedB = convertedB;

        Mat difference = outputs.CreateImage(DifferencePort);
        Cv2.Absdiff(left, right, difference);

        // MSE: the mean of the squared differences over all values (every channel of every pixel).
        // Norm L2SQR is exactly their sum.
        double mse = Cv2.Norm(left, right, NormTypes.L2SQR) / ((double)left.Total() * channels);
        outputs.SetNumber(MsePort, mse);

        // PSNR = 10 * log10(255^2 / MSE), in decibels: ~30 dB looks close, 40+ dB is hard to tell apart.
        // For identical images MSE is 0; OpenCV then divides by a tiny epsilon instead and returns ~361 dB.
        outputs.SetNumber(PsnrPort, Cv2.PSNR(left, right, 255));

        // SSIM (structural similarity) compares local brightness, contrast and structure in small windows -
        // closer to what the eye sees than MSE. 1 = identical. OpenCV gives one value per channel: averaged.
        using var ssimMap = new Mat(); // the per-pixel map is not needed, but the function wants somewhere to write it
        Scalar ssim = QualitySSIM.Compute(left, right, ssimMap);
        outputs.SetNumber(SsimPort, Enumerable.Range(0, channels).Average(c => ssim[c]));

        outputs.SetNumber(MaxPort, Cv2.Norm(left, right, NormTypes.INF));

        // Changed %: a pixel is changed when ANY channel differs by more than Tolerance - so per pixel, the
        // largest difference over the channels.
        using Mat largest = LargestOverChannels(difference);
        using var changed = new Mat();
        Cv2.Compare(largest, Scalar.All(tolerance), changed, CmpTypes.GT);
        outputs.SetNumber(ChangedPort, 100.0 * Cv2.CountNonZero(changed) / largest.Total());
    }

    /// <summary>One channel: per pixel the maximum of all channels (a new Mat; the caller disposes it).</summary>
    private static Mat LargestOverChannels(Mat image)
    {
        if (image.Channels() == 1)
        {
            return image.Clone();
        }
        Mat[] planes = Cv2.Split(image);
        try
        {
            Mat largest = planes[0].Clone();
            foreach (Mat plane in planes.Skip(1))
            {
                Cv2.Max(largest, plane, largest);
            }
            return largest;
        }
        finally
        {
            foreach (Mat plane in planes)
            {
                plane.Dispose();
            }
        }
    }
}
