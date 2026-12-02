using OpenCvSharp;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.Filters;
using static VisionNodes.Core.Tests.Nodes.NodeHarness;

namespace VisionNodes.Core.Tests.Nodes;

public class SharpenNodeTests
{
    /// <summary>A soft vertical edge: 60 on the left, 190 on the right of x = 50, blurred with sigma 2.</summary>
    private static Mat SoftEdge()
    {
        var image = new Mat(40, 100, MatType.CV_8UC1, Scalar.All(60));
        Cv2.Rectangle(image, new Rect(50, 0, 50, 40), Scalar.All(190), -1);
        Cv2.GaussianBlur(image, image, new Size(0, 0), 2);
        return image;
    }

    private static Mat Sharpen(Mat input, double amount, double radius = 2, int threshold = 0)
    {
        var node = new SharpenNode { Amount = amount, Radius = radius, Threshold = threshold };
        using EvaluationCache cache = Run(node, input, PortType.GrayImage);
        return cache.GetImage(node.Id, SharpenNode.OutputPort)!.Clone();
    }

    [Fact]
    public void Sharpen_MakesTheEdgeSteeper_AndLeavesFlatAreasAlone()
    {
        using Mat soft = SoftEdge();
        using Mat sharp = Sharpen(soft, amount: 1.5);

        // Across the edge (x = 48 -> 51) the jump is bigger after sharpening.
        int before = soft.At<byte>(20, 51) - soft.At<byte>(20, 48);
        int after = sharp.At<byte>(20, 51) - sharp.At<byte>(20, 48);
        Assert.True(after > before, $"edge step {before} -> {after}");

        // The typical "halo": just beside the edge the dark side gets darker, the bright side brighter.
        Assert.True(sharp.At<byte>(20, 46) < soft.At<byte>(20, 46));
        Assert.True(sharp.At<byte>(20, 54) > soft.At<byte>(20, 54));

        // Far from the edge the image equals its blur, so nothing changes.
        Assert.Equal(60, sharp.At<byte>(20, 5));
        Assert.Equal(190, sharp.At<byte>(20, 95));
    }

    [Fact]
    public void Sharpen_AmountZero_ChangesNothing()
    {
        using Mat soft = SoftEdge();
        using Mat same = Sharpen(soft, amount: 0);

        Assert.Equal(0, Cv2.Norm(soft, same, NormTypes.INF));
    }

    [Fact]
    public void Sharpen_Threshold_KeepsWeakNoiseUntouched()
    {
        // Flat gray with weak noise (+-2): with a threshold of 10 there is no "detail" anywhere -> unchanged;
        // without a threshold the noise itself gets sharpened (amplified).
        var random = new Random(5);
        var values = new byte[60 * 60];
        for (int i = 0; i < values.Length; i++)
        {
            values[i] = (byte)(128 + random.Next(-2, 3));
        }
        using Mat noisy = GrayFrom(60, 60, values);

        using Mat kept = Sharpen(noisy, amount: 2, radius: 1, threshold: 10);
        using Mat amplified = Sharpen(noisy, amount: 2, radius: 1, threshold: 0);

        Assert.Equal(0, Cv2.Norm(noisy, kept, NormTypes.INF));
        Cv2.MeanStdDev(noisy, out _, out Scalar before);
        Cv2.MeanStdDev(amplified, out _, out Scalar after);
        Assert.True(after.Val0 > before.Val0 * 1.5, $"noise {before.Val0:0.00} -> {after.Val0:0.00}");
    }

    [Fact]
    public void Sharpen_Colour_StaysColour()
    {
        using var image = new Mat(30, 30, MatType.CV_8UC3, new Scalar(20, 120, 220));
        var node = new SharpenNode();

        using EvaluationCache cache = Run(node, image, PortType.Image);

        Assert.Equal(MatType.CV_8UC3, cache.GetImage(node.Id, SharpenNode.OutputPort)!.Type());
    }
}
