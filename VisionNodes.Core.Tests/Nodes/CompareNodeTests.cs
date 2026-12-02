using OpenCvSharp;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.Analysis;
using static VisionNodes.Core.Tests.Nodes.NodeHarness;

namespace VisionNodes.Core.Tests.Nodes;

public class CompareNodeTests
{
    private static EvaluationCache Compare(CompareNode node, Mat a, Mat b, PortType type = PortType.GrayImage) =>
        Run(node, (CompareNode.InputA, a, type), (CompareNode.InputB, b, type));

    /// <summary>A smooth gradient (SSIM needs some structure; a flat image is a degenerate case).</summary>
    private static Mat Gradient()
    {
        var image = new Mat(64, 64, MatType.CV_8UC1);
        for (int y = 0; y < 64; y++)
        {
            for (int x = 0; x < 64; x++)
            {
                image.Set(y, x, (byte)(x * 3 + y));
            }
        }
        return image;
    }

    [Fact]
    public void IdenticalImages_HaveNoDifference()
    {
        using Mat image = Gradient();
        using Mat copy = image.Clone();
        var node = new CompareNode();

        using EvaluationCache cache = Compare(node, image, copy);

        Assert.Equal(0, cache.GetNumber(node.Id, CompareNode.MsePort));
        Assert.Equal(0, cache.GetNumber(node.Id, CompareNode.MaxPort));
        Assert.Equal(0, cache.GetNumber(node.Id, CompareNode.ChangedPort));
        Assert.Equal(1, cache.GetNumber(node.Id, CompareNode.SsimPort)!.Value, precision: 6);
        Assert.True(cache.GetNumber(node.Id, CompareNode.PsnrPort) > 100); // "no error": OpenCV's ~361 dB
        Assert.Equal(0, Cv2.CountNonZero(cache.GetImage(node.Id, CompareNode.DifferencePort)!));
    }

    [Fact]
    public void KnownDifference_GivesTheTextbookNumbers()
    {
        // B = A + 10 everywhere: MSE = 100, PSNR = 10 log10(255^2 / 100) = 28.13 dB, max difference 10.
        using var a = new Mat(40, 40, MatType.CV_8UC1, Scalar.All(100));
        using var b = new Mat(40, 40, MatType.CV_8UC1, Scalar.All(110));
        var node = new CompareNode { Tolerance = 5 };

        using EvaluationCache cache = Compare(node, a, b);

        Assert.Equal(100, cache.GetNumber(node.Id, CompareNode.MsePort)!.Value, precision: 6);
        Assert.Equal(28.13, cache.GetNumber(node.Id, CompareNode.PsnrPort)!.Value, precision: 2);
        Assert.Equal(10, cache.GetNumber(node.Id, CompareNode.MaxPort));
        Assert.Equal(100, cache.GetNumber(node.Id, CompareNode.ChangedPort)); // 10 > tolerance 5 everywhere
    }

    [Fact]
    public void Tolerance_IgnoresSmallDifferences()
    {
        using var a = new Mat(10, 10, MatType.CV_8UC1, Scalar.All(100));
        using Mat b = a.Clone();
        Cv2.Rectangle(b, new Rect(0, 0, 10, 5), Scalar.All(103), -1);  // top half: off by 3
        b.Set(9, 9, (byte)150);                                          // one pixel: off by 50
        var node = new CompareNode { Tolerance = 3 };

        using EvaluationCache cache = Compare(node, a, b);

        Assert.Equal(1, cache.GetNumber(node.Id, CompareNode.ChangedPort)); // 1 pixel of 100 = 1 %
    }

    [Fact]
    public void Noise_LowersSsim()
    {
        using Mat clean = Gradient();
        using Mat noisy = clean.Clone();
        using var noise = new Mat(noisy.Size(), MatType.CV_8UC1);
        Cv2.SetTheRNG(7);
        Cv2.Randu(noise, Scalar.All(0), Scalar.All(40));
        Cv2.Add(noisy, noise, noisy);
        var node = new CompareNode();

        using EvaluationCache cache = Compare(node, clean, noisy);

        Assert.InRange(cache.GetNumber(node.Id, CompareNode.SsimPort)!.Value, 0, 0.95);
    }

    [Fact]
    public void GrayAndColour_AreComparedInColour()
    {
        using var gray = new Mat(8, 8, MatType.CV_8UC1, Scalar.All(50));
        using var colour = new Mat(8, 8, MatType.CV_8UC3, new Scalar(50, 50, 60));
        var node = new CompareNode();

        using EvaluationCache cache = Run(node, (CompareNode.InputA, gray, PortType.GrayImage), (CompareNode.InputB, colour, PortType.Image));

        Assert.Equal(MatType.CV_8UC3, cache.GetImage(node.Id, CompareNode.DifferencePort)!.Type());
        Assert.Equal(10, cache.GetNumber(node.Id, CompareNode.MaxPort));
    }

    [Fact]
    public void DifferentSizes_FailWithMessage()
    {
        using var a = new Mat(8, 8, MatType.CV_8UC1, Scalar.All(0));
        using var b = new Mat(8, 9, MatType.CV_8UC1, Scalar.All(0));
        var node = new CompareNode();

        using EvaluationCache cache = RunUnchecked(node, (CompareNode.InputA, a, PortType.GrayImage), (CompareNode.InputB, b, PortType.GrayImage));

        Assert.Equal(NodeStatus.Failed, cache.GetOutcome(node.Id)?.Status);
    }
}
