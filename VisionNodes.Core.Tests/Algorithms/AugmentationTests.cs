using OpenCvSharp;
using VisionNodes.Core.Algorithms;

namespace VisionNodes.Core.Tests.Algorithms;

/// <summary>Augmented copies: the objects move with the picture, the same seed gives the same copy.</summary>
public sealed class AugmentationTests
{
    private static readonly AugmentSettings Geometry = new(Flip: true, RotateDegrees: 30, ScalePercent: 20, ShiftPercent: 10,
        Brightness: 0, ContrastPercent: 0, SaturationPercent: 0, HueDegrees: 0, BlurSigma: 0, NoiseSigma: 0, MinVisiblePercent: 0);

    /// <summary>A dark 120 x 80 picture with two bright objects, and their labels 1 and 2.</summary>
    private static (Mat Image, Mat Labels) Scene()
    {
        var image = new Mat(80, 120, MatType.CV_8UC3, Scalar.All(10));
        var labels = new Mat(80, 120, MatType.CV_32SC1, Scalar.All(0));
        image[new Rect(20, 20, 30, 16)].SetTo(Scalar.All(240));
        labels[new Rect(20, 20, 30, 16)].SetTo(Scalar.All(1));
        image[new Rect(70, 40, 12, 24)].SetTo(Scalar.All(240));
        labels[new Rect(70, 40, 12, 24)].SetTo(Scalar.All(2));
        return (image, labels);
    }

    [Fact]
    public void Objects_MoveWithThePicture()
    {
        (Mat image, Mat labels) = Scene();
        using (image)
        using (labels)
        {
            for (int seed = 1; seed <= 20; seed++)
            {
                (Mat copy, Mat moved) = Augmentation.Apply(image, labels, Geometry, seed);
                using (copy)
                using (moved)
                using (var gray = copy.CvtColor(ColorConversionCodes.BGR2GRAY))
                using (var objects = new Mat())
                using (var background = new Mat())
                {
                    Cv2.Compare(moved, Scalar.All(0), objects, CmpTypes.GT);
                    Cv2.BitwiseNot(objects, background);
                    // Where the labels say "object", the copy is bright; elsewhere dark (only the edge pixels blend).
                    Assert.True(Cv2.Mean(gray, objects).Val0 > 200, $"seed {seed}: objects {Cv2.Mean(gray, objects).Val0}");
                    Assert.True(Cv2.Mean(gray, background).Val0 < 30, $"seed {seed}: background {Cv2.Mean(gray, background).Val0}");
                }
            }
        }
    }

    [Fact]
    public void SameSeed_SameCopy_OtherSeed_OtherCopy()
    {
        AugmentSettings all = Geometry with { Brightness = 30, ContrastPercent = 20, SaturationPercent = 30, HueDegrees = 10, BlurSigma = 2, NoiseSigma = 10 };
        (Mat image, Mat labels) = Scene();
        using (image)
        using (labels)
        {
            (Mat a, Mat la) = Augmentation.Apply(image, labels, all, 7);
            (Mat b, Mat lb) = Augmentation.Apply(image, labels, all, 7);
            (Mat c, Mat lc) = Augmentation.Apply(image, labels, all, 8);
            using (a) using (la) using (b) using (lb) using (c) using (lc)
            {
                Assert.Equal(0, Cv2.Norm(a, b, NormTypes.L1));
                Assert.Equal(0, Cv2.Norm(la, lb, NormTypes.L1));
                Assert.NotEqual(0, Cv2.Norm(a, c, NormTypes.L1));
            }
        }
    }

    [Fact]
    public void ObjectsMostlyOutside_LoseTheirLabel()
    {
        // An object at the left edge, shifted up to 30 %: sometimes it leaves the picture, sometimes not.
        AugmentSettings shift = Geometry with { Flip = false, RotateDegrees = 0, ScalePercent = 0, ShiftPercent = 30, MinVisiblePercent = 90 };
        using var image = new Mat(80, 120, MatType.CV_8UC3, Scalar.All(10));
        using var labels = new Mat(80, 120, MatType.CV_32SC1, Scalar.All(0));
        labels[new Rect(0, 30, 20, 20)].SetTo(Scalar.All(1));
        bool kept = false, dropped = false;
        for (int seed = 1; seed <= 40; seed++)
        {
            (Mat copy, Mat moved) = Augmentation.Apply(image, labels, shift, seed);
            using (copy)
            using (moved)
            {
                int area = Cv2.CountNonZero(moved);
                // Either (nearly) whole - at least 90 % of the 400 pixels - or no label at all, never a sliver.
                Assert.True(area == 0 || area >= 360, $"seed {seed}: {area} pixels left");
                kept |= area > 0;
                dropped |= area == 0;
            }
        }
        Assert.True(kept && dropped);
    }

    [Fact]
    public void Hue_WrapsAroundRed()
    {
        // Pure red is hue 0: turned by up to 30 degrees either way it must stay near red (0..15 or 165..179),
        // not jump to some middle value because of the wrap-around.
        AugmentSettings hue = Geometry with { Flip = false, RotateDegrees = 0, ScalePercent = 0, ShiftPercent = 0, HueDegrees = 30 };
        using var red = new Mat(8, 8, MatType.CV_8UC3, new Scalar(0, 0, 255));
        using var labels = new Mat(8, 8, MatType.CV_32SC1, Scalar.All(0));
        for (int seed = 1; seed <= 20; seed++)
        {
            (Mat copy, Mat moved) = Augmentation.Apply(red, labels, hue, seed);
            using (copy)
            using (moved)
            using (var hsv = copy.CvtColor(ColorConversionCodes.BGR2HSV))
            {
                byte h = hsv.At<Vec3b>(4, 4).Item0;
                Assert.True(h <= 15 || h >= 165, $"seed {seed}: hue {h}");
            }
        }
    }
}
