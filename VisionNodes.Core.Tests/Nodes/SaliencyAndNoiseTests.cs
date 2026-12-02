using OpenCvSharp;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.Noise;
using VisionNodes.Core.Nodes.Segmentation;
using static VisionNodes.Core.Tests.Nodes.NodeHarness;

namespace VisionNodes.Core.Tests.Nodes;

public class SaliencyAndNoiseTests
{
    /// <summary>A plain gray scene with one red square (70..129) in the middle: obviously the salient part.</summary>
    private static Mat SceneWithObject()
    {
        var image = new Mat(200, 200, MatType.CV_8UC3, new Scalar(110, 110, 110));
        Cv2.Rectangle(image, new Rect(70, 70, 60, 60), new Scalar(30, 30, 230), -1);
        return image;
    }

    private static (Mat Map, Mat Mask, EvaluationCache Cache) RunSaliency(SaliencyMethod method, Mat image)
    {
        var node = new SaliencyNode { Method = method };
        EvaluationCache cache = Run(node, image, PortType.Image);
        return (cache.GetImage(node.Id, SaliencyNode.MapPort)!, cache.GetImage(node.Id, SaliencyNode.MaskPort)!, cache);
    }

    [Fact]
    public void Saliency_FineGrained_FindsTheObject_NotTheBackground()
    {
        using Mat image = SceneWithObject();
        (Mat map, Mat mask, EvaluationCache cache) = RunSaliency(SaliencyMethod.FineGrained, image);
        using (cache)
        {
            Assert.Equal((image.Size(), MatType.CV_8UC1), (map.Size(), map.Type()));
            Assert.True(map.At<byte>(100, 100) > map.At<byte>(10, 10), "the object should be more salient than the corner");
            Assert.Equal(255, mask.At<byte>(100, 100));
            Assert.Equal(0, mask.At<byte>(10, 10));
        }
    }

    [Fact]
    public void Saliency_SpectralResidual_MarksTheObjectsBorder()
    {
        // Spectral residual reacts to what is UNEXPECTED in the frequency spectrum. On a flat drawing that is
        // the border of the object - not its uniform inside (measured: border 11, background 2, inside 1).
        using Mat image = SceneWithObject();
        (Mat map, Mat mask, EvaluationCache cache) = RunSaliency(SaliencyMethod.SpectralResidual, image);
        using (cache)
        {
            Assert.Equal((image.Size(), MatType.CV_8UC1), (map.Size(), map.Type()));
            Assert.True(map.At<byte>(100, 67) > map.At<byte>(100, 40), "just outside the border vs. the background halfway");
            int salient = Cv2.CountNonZero(mask);
            Assert.InRange(salient, 1, 200 * 200 / 2); // something, but not half the image
        }
    }

    // ---- noise ----

    /// <summary>How many pixels have exactly this value (Compare + CountNonZero; no temporary left undisposed).</summary>
    private static int CountEqual(Mat image, double value)
    {
        using var equal = new Mat();
        Cv2.Compare(image, Scalar.All(value), equal, CmpTypes.EQ);
        return Cv2.CountNonZero(equal);
    }

    private static Mat Flat(byte value, int size = 200) => new(size, size, MatType.CV_8UC1, Scalar.All(value));

    private static Mat AddNoise(Mat input, NoiseKind kind, double sigma, int seed = 1)
    {
        var node = new AddNoiseNode { Kind = kind, Sigma = sigma, Seed = seed };
        using EvaluationCache cache = Run(node, input, PortType.GrayImage);
        return cache.GetImage(node.Id, AddNoiseNode.OutputPort)!.Clone(); // a copy: the cache is disposed here
    }

    [Theory]
    [InlineData(NoiseKind.Gaussian)]
    [InlineData(NoiseKind.Uniform)] // the same standard deviation, by design
    public void AddNoise_HasTheRequestedStandardDeviation(NoiseKind kind)
    {
        using Mat input = Flat(128);
        using Mat noisy = AddNoise(input, kind, sigma: 20);

        Cv2.MeanStdDev(noisy, out Scalar mean, out Scalar deviation);
        Assert.InRange(mean.Val0, 127, 129);       // unbiased: as much up as down
        Assert.InRange(deviation.Val0, 19, 21);    // 40 000 pixels: the estimate is close
    }

    [Fact]
    public void AddNoise_Uniform_StaysWithinItsRange()
    {
        using Mat input = Flat(128);
        using Mat noisy = AddNoise(input, NoiseKind.Uniform, sigma: 20);

        Cv2.MinMaxLoc(noisy, out double min, out double max);
        // Uniform with standard deviation 20 spans +-20 * sqrt(3) = +-34.6.
        Assert.True(min >= 128 - 35 && max <= 128 + 35, $"range {min}..{max}");
    }

    [Fact]
    public void AddNoise_Speckle_GrowsWithBrightness()
    {
        using Mat black = Flat(0);
        using Mat gray = Flat(128);
        using Mat noisyBlack = AddNoise(black, NoiseKind.Speckle, sigma: 20);
        using Mat noisyGray = AddNoise(gray, NoiseKind.Speckle, sigma: 20);

        Assert.Equal(0, Cv2.CountNonZero(noisyBlack)); // multiplicative: 0 * anything = 0
        Cv2.MeanStdDev(noisyGray, out _, out Scalar deviation);
        Assert.InRange(deviation.Val0, 9, 11);        // 20 at white, so about 128 / 255 * 20 = 10 here
    }

    [Fact]
    public void AddNoise_SameSeed_SameNoise_OtherSeed_OtherNoise()
    {
        using Mat input = Flat(128, size: 50);
        using Mat first = AddNoise(input, NoiseKind.Gaussian, 20, seed: 7);
        using Mat again = AddNoise(input, NoiseKind.Gaussian, 20, seed: 7);
        using Mat other = AddNoise(input, NoiseKind.Gaussian, 20, seed: 8);

        Assert.Equal(0, Cv2.Norm(first, again, NormTypes.INF));
        Assert.NotEqual(0, Cv2.Norm(first, other, NormTypes.INF));
    }

    [Fact]
    public void SaltAndPepper_ChangesTheRequestedShareOfPixels()
    {
        using Mat input = Flat(128);
        var node = new SaltAndPepperNode { Amount = 0.1, SaltShare = 0.5 };

        using EvaluationCache cache = Run(node, input, PortType.GrayImage);
        Mat noisy = cache.GetImage(node.Id, SaltAndPepperNode.OutputPort)!;

        int white = CountEqual(noisy, 255), black = CountEqual(noisy, 0);
        // 10 % of 40 000 pixels, half white, half black - random, so with a margin.
        Assert.InRange(white, 1600, 2400);
        Assert.InRange(black, 1600, 2400);
        Assert.Equal(40_000 - white - black, CountEqual(noisy, 128)); // the rest is untouched
    }

    [Fact]
    public void SaltAndPepper_OnAMask_GivesAMask()
    {
        using Mat mask = Flat(0, size: 50);
        Cv2.Rectangle(mask, new Rect(10, 10, 30, 30), Scalar.All(255), -1);
        var graph = new Graph();
        var source = graph.AddNode(new MatSourceNode(PortType.BinaryMask, mask));
        var node = graph.AddNode(new SaltAndPepperNode { Amount = 0.2 });
        graph.Connect(source.Id, "out", node.Id, SaltAndPepperNode.InputPort);

        // The type follows the input: white and black pixels keep a 0/255 mask a mask...
        Assert.Equal(PortType.BinaryMask, graph.GetOutputType(node.Id, SaltAndPepperNode.OutputPort));
        using EvaluationCache cache = GraphEvaluator.Evaluate(graph);
        Mat noisy = cache.GetImage(node.Id, SaltAndPepperNode.OutputPort)!;
        // ...and so do the values.
        Assert.Equal(50 * 50, CountEqual(noisy, 0) + CountEqual(noisy, 255));
    }

    // ---- denoising ----

    /// <summary>
    /// image -> Add noise (Gaussian, fixed seed) -> Denoise. Returns copies of the noisy and the denoised image.
    /// </summary>
    private static (Mat Noisy, Mat Denoised) NoiseThenDenoise(Mat clean, PortType type, double sigma, double strength)
    {
        var graph = new Graph();
        var source = graph.AddNode(new MatSourceNode(type, clean));
        var noise = graph.AddNode(new AddNoiseNode { Sigma = sigma, Seed = 3 });
        var denoise = graph.AddNode(new NonLocalMeansNode { Strength = strength, ColourStrength = strength });
        graph.Connect(source.Id, "out", noise.Id, AddNoiseNode.InputPort);
        graph.Connect(noise.Id, AddNoiseNode.OutputPort, denoise.Id, NonLocalMeansNode.InputPort);

        using EvaluationCache cache = GraphEvaluator.Evaluate(graph);
        Assert.Equal(NodeStatus.Succeeded, cache.GetOutcome(denoise.Id)?.Status);
        return (cache.GetImage(noise.Id, AddNoiseNode.OutputPort)!.Clone(),
                cache.GetImage(denoise.Id, NonLocalMeansNode.OutputPort)!.Clone());
    }

    [Fact]
    public void NonLocalMeans_RemovesGaussianNoise_KeepsTheBrightness()
    {
        using Mat clean = Flat(128, size: 120);
        (Mat noisy, Mat denoised) = NoiseThenDenoise(clean, PortType.GrayImage, sigma: 20, strength: 20);
        using (noisy)
        using (denoised)
        {
            Cv2.MeanStdDev(noisy, out _, out Scalar before);
            Cv2.MeanStdDev(denoised, out Scalar mean, out Scalar after);
            Assert.InRange(before.Val0, 18, 22);
            Assert.True(after.Val0 < before.Val0 / 3, $"noise left: {after.Val0:0.0} (was {before.Val0:0.0})");
            Assert.InRange(mean.Val0, 126, 130);
        }
    }

    [Fact]
    public void NonLocalMeans_KeepsAnEdgeSharp()
    {
        // Left half 60, right half 190, a vertical edge at x = 60. A blur would mix the two sides near the edge;
        // non-local means averages a pixel only with SIMILAR patches (other edge pixels), so the edge survives.
        using var clean = new Mat(80, 120, MatType.CV_8UC1, Scalar.All(60));
        Cv2.Rectangle(clean, new Rect(60, 0, 60, 80), Scalar.All(190), -1);
        (Mat noisy, Mat denoised) = NoiseThenDenoise(clean, PortType.GrayImage, sigma: 15, strength: 15);
        using (noisy)
        using (denoised)
        {
            double ColumnMean(int x)
            {
                using var column = new Mat(denoised, new Rect(x, 0, 1, denoised.Rows));
                return Cv2.Mean(column).Val0;
            }
            Assert.InRange(ColumnMean(58), 45, 75);   // two pixels left of the edge: still the dark side
            Assert.InRange(ColumnMean(61), 175, 205); // one pixel right of it: already the bright side
        }
    }

    [Fact]
    public void NonLocalMeans_Colour_StaysColour_AndGetsCleaner()
    {
        using var clean = new Mat(100, 100, MatType.CV_8UC3, new Scalar(40, 120, 200));
        (Mat noisy, Mat denoised) = NoiseThenDenoise(clean, PortType.Image, sigma: 20, strength: 15);
        using (noisy)
        using (denoised)
        {
            Assert.Equal(MatType.CV_8UC3, denoised.Type());
            Cv2.MeanStdDev(noisy, out _, out Scalar before);
            Cv2.MeanStdDev(denoised, out _, out Scalar after);
            for (int channel = 0; channel < 3; channel++)
            {
                Assert.True(after[channel] < before[channel] / 2, $"channel {channel}: {after[channel]:0.0} vs {before[channel]:0.0}");
            }
        }
    }
}
