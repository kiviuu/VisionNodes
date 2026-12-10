using OpenCvSharp;

namespace VisionNodes.Core.Algorithms;

/// <summary>
/// The foreground of a found segmentation against the true one, as plain masks (which object is which does not
/// matter): the overlap, the areas and how far apart the outlines are. See <see cref="SegmentationOverlap"/>.
/// </summary>
/// <param name="Dice">2 |found AND true| / (|found| + |true|); 1 for two empty masks.</param>
/// <param name="FoundArea">Foreground pixels found.</param>
/// <param name="TruthArea">Foreground pixels of the truth.</param>
/// <param name="Hausdorff">
/// The largest distance (pixels) from a point of one outline to the nearest point of the other - the worst place.
/// 0 for two empty masks, null when only one is empty (there is no outline to measure to).
/// </param>
/// <param name="Hausdorff95">The same, but the 95th percentile of those distances: a few stray pixels do not decide it.</param>
public sealed record OverlapScores(double Dice, long FoundArea, long TruthArea, double? Hausdorff, double? Hausdorff95)
{
    /// <summary>Found minus true foreground pixels: positive = too much found, negative = too little.</summary>
    public long AreaDifference => FoundArea - TruthArea;

    /// <summary>
    /// <see cref="AreaDifference"/> in percent of the true area; 0 when both are empty, null when only the truth is
    /// (a percentage of nothing).
    /// </summary>
    public double? AreaDifferencePercent => TruthArea > 0
        ? 100.0 * AreaDifference / TruthArea
        : FoundArea == 0 ? 0 : null;
}

/// <summary>
/// Dice, area difference and Hausdorff distance of two segmentations - the usual numbers of medical segmentation
/// (BraTS, ISIC), next to the object-level ones of <see cref="SegmentationEvaluation"/>.
/// </summary>
/// <remarks>
/// <para>
/// The outline of a mask = its pixels that touch the background through a side (mask minus its erosion with a 3 x 3
/// cross; outside the image counts as background, so an object cut by the image border has an outline there too).
/// The distance of every outline pixel to the nearest pixel of the other outline comes from OpenCV's exact
/// Euclidean distance transform - no own geometry. The definition is the one of medpy (hd, hd95), which most papers
/// use.
/// </para>
/// <para>
/// The 95th percentile interpolates linearly between the two nearest of the sorted distances, exactly as NumPy's
/// percentile does (also its way of rounding), so the exported script gives the identical number.
/// </para>
/// </remarks>
public static class SegmentationOverlap
{
    /// <summary>Compares the foreground (label &gt; 0) of two label maps (CV_32SC1, same size).</summary>
    public static OverlapScores Measure(Mat found, Mat truth)
    {
        MatGuards.RequireType(found, MatType.CV_32SC1, nameof(found));
        MatGuards.RequireType(truth, MatType.CV_32SC1, nameof(truth));
        if (found.Size() != truth.Size())
        {
            throw new InvalidOperationException(
                $"The found objects ({found.Width} x {found.Height}) and the ground truth ({truth.Width} x {truth.Height}) differ in size.");
        }
        using Mat a = Foreground(found);
        using Mat b = Foreground(truth);
        using var both = new Mat();
        Cv2.BitwiseAnd(a, b, both);
        long foundArea = Cv2.CountNonZero(a), truthArea = Cv2.CountNonZero(b), shared = Cv2.CountNonZero(both);
        double dice = foundArea + truthArea == 0 ? 1 : 2.0 * shared / (foundArea + truthArea);

        if (foundArea == 0 || truthArea == 0)
        {
            double? none = foundArea == truthArea ? 0 : null; // both empty: identical; one empty: no outline to measure to
            return new OverlapScores(dice, foundArea, truthArea, none, none);
        }
        using Mat outlineA = Outline(a);
        using Mat outlineB = Outline(b);
        var distances = new List<double>();
        AddDistances(outlineA, outlineB, distances); // from the found outline to the true one
        AddDistances(outlineB, outlineA, distances); // and back: the Hausdorff distance is symmetric
        distances.Sort();
        return new OverlapScores(dice, foundArea, truthArea, distances[^1], Percentile(distances, 95));
    }

    /// <summary>
    /// NumPy's percentile (method "linear") of sorted values: index (n - 1) q / 100, linear between its neighbours,
    /// computed like NumPy's _lerp - from the upper neighbour when the fraction is 0.5 or more.
    /// </summary>
    public static double Percentile(IReadOnlyList<double> sorted, double q)
    {
        ArgumentOutOfRangeException.ThrowIfZero(sorted.Count);
        double index = (sorted.Count - 1) * (q / 100);
        int below = (int)Math.Floor(index);
        int above = Math.Min(below + 1, sorted.Count - 1);
        double t = index - below;
        double a = sorted[below], b = sorted[above];
        double difference = b - a;
        return t >= 0.5 ? b - difference * (1 - t) : a + difference * t;
    }

    private static Mat Foreground(Mat labels)
    {
        var mask = new Mat();
        Cv2.Compare(labels, Scalar.All(0), mask, CmpTypes.GT);
        return mask;
    }

    /// <summary>The mask's pixels with a background pixel (or the image border) beside them.</summary>
    private static Mat Outline(Mat mask)
    {
        using Mat cross = Cv2.GetStructuringElement(MorphShapes.Cross, new Size(3, 3));
        using var inner = new Mat();
        // Constant 0 outside: the image border is background, so objects cut by it get an outline there.
        Cv2.Erode(mask, inner, cross, borderType: BorderTypes.Constant, borderValue: Scalar.All(0));
        var outline = new Mat();
        Cv2.Subtract(mask, inner, outline);
        return outline;
    }

    /// <summary>For every pixel of <paramref name="from"/>: the distance to the nearest pixel of <paramref name="to"/>.</summary>
    private static void AddDistances(Mat from, Mat to, List<double> distances)
    {
        using var notTo = new Mat();
        Cv2.BitwiseNot(to, notTo); // the transform measures the distance to the nearest ZERO pixel
        using var distance = new Mat();
        Cv2.DistanceTransform(notTo, distance, DistanceTypes.L2, DistanceTransformMasks.Precise);
        using var points = new Mat();
        Cv2.FindNonZero(from, points);
        if (points.Empty())
        {
            return;
        }
        points.GetArray(out Point[] where);
        ReadOnlySpan<float> values = distance.AsSpan<float>(); // a new Mat from the transform: continuous
        int width = distance.Cols;
        foreach (Point p in where)
        {
            distances.Add(values[p.Y * width + p.X]);
        }
    }
}
