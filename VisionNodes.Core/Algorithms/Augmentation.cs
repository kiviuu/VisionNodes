using OpenCvSharp;

namespace VisionNodes.Core.Algorithms;

/// <summary>
/// How strongly augmented copies may differ from the original. Every value is the LARGEST change: each copy draws its
/// own value between "none" and that (in both directions where it makes sense).
/// </summary>
/// <param name="Flip">Mirror left-right in half of the copies.</param>
/// <param name="RotateDegrees">Rotation, -value .. +value degrees.</param>
/// <param name="ScalePercent">Zoom, -value .. +value percent.</param>
/// <param name="ShiftPercent">Shift, -value .. +value percent of the width / height.</param>
/// <param name="Brightness">Added to every pixel, -value .. +value gray levels.</param>
/// <param name="ContrastPercent">Contrast around middle gray, -value .. +value percent.</param>
/// <param name="SaturationPercent">Colour saturation, -value .. +value percent (colour images).</param>
/// <param name="HueDegrees">Hue rotation, -value .. +value degrees (colour images).</param>
/// <param name="BlurSigma">Gaussian blur, sigma 0 .. value.</param>
/// <param name="NoiseSigma">Gaussian noise, standard deviation 0 .. value gray levels.</param>
/// <param name="MinVisiblePercent">An object keeps its annotation only when at least this share of it is still in the picture.</param>
public sealed record AugmentSettings(bool Flip, double RotateDegrees, double ScalePercent, double ShiftPercent,
    double Brightness, double ContrastPercent, double SaturationPercent, double HueDegrees, double BlurSigma,
    double NoiseSigma, double MinVisiblePercent);

/// <summary>
/// Augmented copies of a training image TOGETHER with its objects: the image and its label map go through the same
/// geometric transform, so the annotations of the copy are found again from the moved pixels.
/// </summary>
/// <remarks>
/// <para>
/// Why the label map and not the boxes: a box rotated by 20 degrees is not a box any more - transforming its corners
/// and taking their bounding box makes it too large (the corners of the old box stick out). Warping the LABELS
/// (nearest neighbour: a label stays a label, never a mix of two) and measuring them again gives the tight box and the
/// real outline of what is visible - also for objects cut by the border.
/// </para>
/// <para>
/// Every random value comes from ONE System.Random created from the copy's seed, drawn in a fixed order, and the noise
/// from an OpenCV RNG with the same seed. Same seed = same copy, whichever thread makes it and in whatever order.
/// (Not Cv2.Randn: it uses OpenCV's global generator, shared by all threads of a parallel batch.)
/// </para>
/// </remarks>
public static class Augmentation
{
    /// <summary>A copy of <paramref name="image"/> and <paramref name="labels"/>; the caller disposes both results.</summary>
    /// <param name="image">8-bit, 1, 3 or 4 channels. Not changed.</param>
    /// <param name="labels">CV_32SC1 label map of the same size. Not changed.</param>
    public static (Mat Image, Mat Labels) Apply(Mat image, Mat labels, AugmentSettings settings, int seed)
    {
        (Mat copy, IReadOnlyList<Mat?> moved) = Apply(image, [labels], settings, seed);
        return (copy, moved[0]!);
    }

    /// <summary>
    /// A copy of <paramref name="image"/> and of every label map (one per class; null stays null), all moved by the
    /// SAME transform. The caller disposes the results.
    /// </summary>
    public static (Mat Image, IReadOnlyList<Mat?> Labels) Apply(Mat image, IReadOnlyList<Mat?> labels,
        AugmentSettings settings, int seed)
    {
        foreach (Mat map in labels.OfType<Mat>())
        {
            MatGuards.RequireType(map, MatType.CV_32SC1, nameof(labels));
            if (image.Size() != map.Size())
            {
                throw new ArgumentException("The labels must have the size of the image.", nameof(labels));
            }
        }
        var random = new Random(seed);
        double Spread(double range) => range <= 0 ? 0 : (random.NextDouble() * 2 - 1) * range;

        // Draw everything first, in a fixed order: the values of a copy do not depend on which steps apply.
        bool flip = settings.Flip && random.NextDouble() < 0.5;
        double angle = Spread(settings.RotateDegrees);
        double scale = 1 + Spread(settings.ScalePercent) / 100;
        double shiftX = Spread(settings.ShiftPercent) / 100 * image.Width;
        double shiftY = Spread(settings.ShiftPercent) / 100 * image.Height;
        double brightness = Spread(settings.Brightness);
        double contrast = 1 + Spread(settings.ContrastPercent) / 100;
        double saturation = 1 + Spread(settings.SaturationPercent) / 100;
        double hue = Spread(settings.HueDegrees);
        double blur = settings.BlurSigma <= 0 ? 0 : random.NextDouble() * settings.BlurSigma;
        double noise = settings.NoiseSigma <= 0 ? 0 : random.NextDouble() * settings.NoiseSigma;

        Mat outImage = new();
        var outLabels = new List<Mat?>(labels.Count);
        try
        {
            using Mat? matrix = Matrix(image.Size(), flip, angle, scale, shiftX, shiftY);
            Warp(image, outImage, matrix, InterpolationFlags.Linear);
            foreach (Mat? map in labels)
            {
                if (map is null)
                {
                    outLabels.Add(null);
                    continue;
                }
                var moved = new Mat();
                outLabels.Add(moved);
                // Nearest neighbour: a label stays a label, never a blend of two neighbouring ones.
                Warp(map, moved, matrix, InterpolationFlags.Nearest);
                DropMostlyHidden(map, moved, scale * scale, settings.MinVisiblePercent);
            }
            Photometry(outImage, brightness, contrast, saturation, hue, blur, noise, seed);
            return (outImage, outLabels);
        }
        catch
        {
            outImage.Dispose();
            foreach (Mat? map in outLabels)
            {
                map?.Dispose();
            }
            throw;
        }
    }

    /// <summary>
    /// One affine transform for the image and every label map: rotation and zoom around the centre, a shift, then
    /// the mirror. Null when nothing moves (then the maps are just copied).
    /// </summary>
    private static Mat? Matrix(Size size, bool flip, double angle, double scale, double shiftX, double shiftY)
    {
        if (!flip && angle == 0 && scale == 1 && shiftX == 0 && shiftY == 0)
        {
            return null;
        }
        Mat matrix = Cv2.GetRotationMatrix2D(new Point2f((size.Width - 1) / 2f, (size.Height - 1) / 2f), angle, scale);
        matrix.Set(0, 2, matrix.At<double>(0, 2) + shiftX);
        matrix.Set(1, 2, matrix.At<double>(1, 2) + shiftY);
        if (flip)
        {
            // Mirror AFTER the transform: x' = (width - 1) - x, i.e. the first row negated, plus width - 1.
            for (int column = 0; column < 3; column++)
            {
                matrix.Set(0, column, -matrix.At<double>(0, column));
            }
            matrix.Set(0, 2, matrix.At<double>(0, 2) + size.Width - 1);
        }
        return matrix;
    }

    /// <summary>
    /// Outside the original picture: black, and label 0 (no object) - a mirrored border (BorderTypes.Reflect) would
    /// invent copies of objects without annotations.
    /// </summary>
    private static void Warp(Mat source, Mat target, Mat? matrix, InterpolationFlags interpolation)
    {
        if (matrix is null)
        {
            source.CopyTo(target);
            return;
        }
        Cv2.WarpAffine(source, target, matrix, source.Size(), interpolation, BorderTypes.Constant, Scalar.All(0));
    }

    /// <summary>
    /// Objects mostly pushed out of the picture lose their label: a sliver of flame at the border, annotated as
    /// "fire", teaches the model to see fire in a few pixels of anything. The share compares the visible pixels with
    /// the original area times the zoom (area grows with its square).
    /// </summary>
    private static void DropMostlyHidden(Mat original, Mat moved, double areaScale, double minVisiblePercent)
    {
        if (minVisiblePercent <= 0)
        {
            return;
        }
        Dictionary<int, int> before = LabelRegions.Find(original).ToDictionary(r => r.Label, r => r.Area);
        var dropped = new HashSet<int>(LabelRegions.Find(moved)
            .Where(r => r.Area < before.GetValueOrDefault(r.Label) * areaScale * minVisiblePercent / 100)
            .Select(r => r.Label));
        if (dropped.Count == 0)
        {
            return;
        }
        // Bookkeeping per pixel, like Filter objects: OpenCV has no "set these label values to 0" for int images.
        Span<int> pixels = moved.AsSpan<int>(); // written by WarpAffine / CopyTo -> continuous
        for (int i = 0; i < pixels.Length; i++)
        {
            if (dropped.Contains(pixels[i]))
            {
                pixels[i] = 0;
            }
        }
    }

    /// <summary>Colour and quality changes, in place: contrast and brightness, saturation and hue, blur, noise.</summary>
    private static void Photometry(Mat image, double brightness, double contrast, double saturation, double hue,
        double blur, double noise, int seed)
    {
        if (contrast != 1 || brightness != 0)
        {
            // out = contrast * (x - 128) + 128 + brightness; ConvertTo saturates to 0..255.
            image.ConvertTo(image, -1, contrast, brightness + 128 * (1 - contrast));
        }
        if (image.Channels() >= 3 && (saturation != 1 || hue != 0))
        {
            ShiftColour(image, saturation, hue);
        }
        if (blur >= 0.3) // below that a 3 x 3 kernel hardly changes a pixel
        {
            Cv2.GaussianBlur(image, image, new Size(0, 0), blur);
        }
        if (noise > 0)
        {
            using var floats = new Mat();
            image.ConvertTo(floats, MatType.CV_32FC(image.Channels()));
            using var gaussian = new Mat(image.Size(), MatType.CV_32FC(image.Channels()));
            // 1 .. int.MaxValue: also a valid seed for Python's cv2.setRNGSeed (a C int), so an exported script
            // draws the same noise.
            new RNG((ulong)((uint)seed % int.MaxValue) + 1).Fill(gaussian, DistributionType.Normal, Scalar.All(0), Scalar.All(noise));
            Cv2.Add(floats, gaussian, floats);
            floats.ConvertTo(image, image.Type()); // rounds and saturates back to 8 bits
        }
    }

    /// <summary>Saturation and hue in HSV (OpenCV's 8-bit hue is 0..179 = degrees / 2). Alpha, if any, stays.</summary>
    private static void ShiftColour(Mat image, double saturation, double hue)
    {
        using var bgr = new Mat();
        if (image.Channels() == 4)
        {
            Cv2.CvtColor(image, bgr, ColorConversionCodes.BGRA2BGR);
        }
        else
        {
            image.CopyTo(bgr);
        }
        using var hsv = new Mat();
        Cv2.CvtColor(bgr, hsv, ColorConversionCodes.BGR2HSV);
        Mat[] channels = Cv2.Split(hsv);
        try
        {
            if (hue != 0)
            {
                // Hue wraps around (red is at both ends of 0..179). In 16 bits: + offset + 180 (never negative), then
                // minus 180 wherever it is 180 or more - twice, which covers any offset up to +-90 (+-180 degrees).
                using var h = new Mat();
                channels[0].ConvertTo(h, MatType.CV_16S, 1, Math.Round(hue / 2) + 180);
                using var over = new Mat();
                for (int i = 0; i < 2; i++)
                {
                    Cv2.Compare(h, Scalar.All(180), over, CmpTypes.GE);
                    Cv2.Subtract(h, Scalar.All(180), h, over);
                }
                h.ConvertTo(channels[0], MatType.CV_8U);
            }
            if (saturation != 1)
            {
                channels[1].ConvertTo(channels[1], -1, saturation, 0);
            }
            Cv2.Merge(channels, hsv);
        }
        finally
        {
            foreach (Mat channel in channels)
            {
                channel.Dispose();
            }
        }
        Cv2.CvtColor(hsv, bgr, ColorConversionCodes.HSV2BGR);
        if (image.Channels() == 4)
        {
            // Put the colour back, keep the image's own alpha.
            Mat[] bgra = Cv2.Split(image);
            Mat[] colour = Cv2.Split(bgr);
            try
            {
                Cv2.Merge([colour[0], colour[1], colour[2], bgra[3]], image);
            }
            finally
            {
                foreach (Mat m in bgra.Concat(colour))
                {
                    m.Dispose();
                }
            }
        }
        else
        {
            bgr.CopyTo(image);
        }
    }
}
