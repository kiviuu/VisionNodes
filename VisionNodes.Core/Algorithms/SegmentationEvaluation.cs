using OpenCvSharp;

namespace VisionNodes.Core.Algorithms;

/// <summary>How well found objects match the true ones (see <see cref="SegmentationEvaluation"/>).</summary>
/// <param name="Correct">Found objects matched to a true one (true positives).</param>
/// <param name="Wrong">Found objects with no true match (false positives).</param>
/// <param name="Missed">True objects nothing was matched to (false negatives).</param>
/// <param name="MeanIoU">The mean IoU of the matched pairs; 0 when none matched.</param>
/// <param name="PixelIoU">Foreground of both maps as plain masks: |found AND true| / |found OR true|.</param>
public sealed record SegmentationScores(int Correct, int Wrong, int Missed, double MeanIoU, double PixelIoU)
{
    /// <summary>Correct / found. Nothing found: 1 when there was nothing to find, else 0.</summary>
    public double Precision => Correct + Wrong == 0 ? (Missed == 0 ? 1 : 0) : (double)Correct / (Correct + Wrong);

    /// <summary>Correct / true objects. Nothing to find: 1 when nothing was found either, else 0.</summary>
    public double Recall => Correct + Missed == 0 ? (Wrong == 0 ? 1 : 0) : (double)Correct / (Correct + Missed);

    /// <summary>The harmonic mean of precision and recall = 2 Correct / (2 Correct + Wrong + Missed); 1 for two empty maps.</summary>
    public double F1 => 2 * Correct + Wrong + Missed == 0 ? 1 : 2.0 * Correct / (2 * Correct + Wrong + Missed);
}

/// <summary>
/// Object-level comparison of a label map with the ground truth: a found object counts as correct when it overlaps a
/// true object with an IoU (intersection over union) of at least the threshold - the usual measure of instance
/// segmentation (e.g. the Data Science Bowl 2018 nuclei, BBBC benchmarks).
/// </summary>
/// <remarks>
/// <para>
/// Own code, because OpenCV has no label-map comparison. The work is bookkeeping: ONE pass over the pixels counts the
/// area of every label and the overlap of every (found, true) pair that touches - a sparse table, so thousands of
/// objects cost no more than a few.
/// </para>
/// <para>
/// Matching: the pairs at or above the threshold, best IoU first, each object used once (greedy). For a threshold of
/// 0.5 or more this is the only possible matching anyway - an object cannot overlap two others by more than half.
/// Ties are broken by the label numbers, so the result never depends on dictionary order (the Python export sorts the
/// same way).
/// </para>
/// </remarks>
public static class SegmentationEvaluation
{
    public static readonly Scalar CorrectColor = new(0, 200, 0);   // BGR: green
    public static readonly Scalar WrongColor = new(0, 0, 230);     // red
    public static readonly Scalar MissedColor = new(230, 120, 0);  // blue

    /// <summary>Compares <paramref name="found"/> with <paramref name="truth"/> (both CV_32SC1, same size; labels &lt;= 0 are background).</summary>
    /// <param name="comparison">
    /// A picture of the result (BGR): correct found objects green, wrong ones red, missed true objects blue.
    /// </param>
    public static SegmentationScores Evaluate(Mat found, Mat truth, double iouThreshold, out Mat comparison)
    {
        MatGuards.RequireType(found, MatType.CV_32SC1, nameof(found));
        MatGuards.RequireType(truth, MatType.CV_32SC1, nameof(truth));
        if (found.Size() != truth.Size())
        {
            throw new InvalidOperationException(
                $"The found objects ({found.Width} x {found.Height}) and the ground truth ({truth.Width} x {truth.Height}) differ in size.");
        }

        Mat f = MatGuards.Continuous(found, out Mat? foundCopy);
        Mat t = MatGuards.Continuous(truth, out Mat? truthCopy);
        try
        {
            ReadOnlySpan<int> fs = f.AsSpan<int>();
            ReadOnlySpan<int> ts = t.AsSpan<int>();
            var foundArea = new Dictionary<int, long>();
            var truthArea = new Dictionary<int, long>();
            var overlap = new Dictionary<(int Found, int Truth), long>();
            long both = 0, any = 0;
            for (int i = 0; i < fs.Length; i++)
            {
                int a = fs[i], b = ts[i];
                if (a > 0)
                {
                    foundArea[a] = foundArea.GetValueOrDefault(a) + 1;
                }
                if (b > 0)
                {
                    truthArea[b] = truthArea.GetValueOrDefault(b) + 1;
                }
                if (a > 0 && b > 0)
                {
                    overlap[(a, b)] = overlap.GetValueOrDefault((a, b)) + 1;
                    both++;
                }
                if (a > 0 || b > 0)
                {
                    any++;
                }
            }

            var candidates = new List<(double IoU, int Found, int Truth)>();
            foreach (((int a, int b), long inter) in overlap)
            {
                double iou = inter / (double)(foundArea[a] + truthArea[b] - inter);
                if (iou >= iouThreshold)
                {
                    candidates.Add((iou, a, b));
                }
            }
            candidates.Sort((x, y) => x.IoU != y.IoU ? y.IoU.CompareTo(x.IoU)
                : x.Found != y.Found ? x.Found.CompareTo(y.Found) : x.Truth.CompareTo(y.Truth));

            var matchedFound = new HashSet<int>();
            var matchedTruth = new HashSet<int>();
            double iouSum = 0;
            foreach ((double iou, int a, int b) in candidates)
            {
                if (!matchedFound.Contains(a) && !matchedTruth.Contains(b))
                {
                    matchedFound.Add(a);
                    matchedTruth.Add(b);
                    iouSum += iou;
                }
            }

            comparison = Draw(fs, ts, f.Size(), matchedFound, matchedTruth);
            int correct = matchedFound.Count;
            return new SegmentationScores(correct, foundArea.Count - correct, truthArea.Count - correct,
                correct == 0 ? 0 : iouSum / correct, any == 0 ? 1 : (double)both / any);
        }
        finally
        {
            foundCopy?.Dispose();
            truthCopy?.Dispose();
        }
    }

    /// <summary>A found object decides its pixel (green / red); where nothing was found, a missed true object shows blue.</summary>
    private static Mat Draw(ReadOnlySpan<int> found, ReadOnlySpan<int> truth, Size size, HashSet<int> matchedFound,
        HashSet<int> matchedTruth)
    {
        var image = new Mat(size, MatType.CV_8UC3, Scalar.All(0));
        Span<Vec3b> pixels = image.AsSpan<Vec3b>();
        Vec3b correct = ToVec(CorrectColor), wrong = ToVec(WrongColor), missed = ToVec(MissedColor);
        for (int i = 0; i < pixels.Length; i++)
        {
            int a = found[i], b = truth[i];
            if (a > 0)
            {
                pixels[i] = matchedFound.Contains(a) ? correct : wrong;
            }
            else if (b > 0 && !matchedTruth.Contains(b))
            {
                pixels[i] = missed;
            }
        }
        return image;

        static Vec3b ToVec(Scalar color) => new((byte)color.Val0, (byte)color.Val1, (byte)color.Val2);
    }
}

/// <summary>How the pixels of a ground truth file describe the objects.</summary>
public enum GroundTruthObjects
{
    [System.ComponentModel.Description("Every connected region of one value (or colour) is one object - masks, " +
        "colourings like BBBC039 (few values, touching objects differ) and label maps alike.")]
    Regions,

    [System.ComponentModel.Description("Every value (or colour) is one object, also when it is in several pieces - a label map.")]
    Values
}

/// <summary>Turns a ground truth image (as stored: 8 / 16-bit, gray or colour) into a label map.</summary>
public static class GroundTruthLabels
{
    /// <summary>CV_32SC1: 0 = background, 1..N = the objects (numbered by value, then region by region).</summary>
    /// <exception cref="InvalidOperationException">A colour image with more than 8 bits per channel.</exception>
    public static Mat FromImage(Mat raw, GroundTruthObjects objects)
    {
        ArgumentNullException.ThrowIfNull(raw);
        using Mat key = Keys(raw);
        int[] values = DistinctPositive(key);
        var labels = new Mat(key.Size(), MatType.CV_32SC1, Scalar.All(0));
        if (objects == GroundTruthObjects.Values)
        {
            // Value -> 1..N in sorted order. One Compare per value: a label map has a few thousand at most.
            for (int i = 0; i < values.Length; i++)
            {
                using Mat mask = new();
                Cv2.Compare(key, values[i], mask, CmpTypes.EQ);
                labels.SetTo(Scalar.All(i + 1), mask);
            }
            return labels;
        }

        int next = 0;
        foreach (int value in values)
        {
            using Mat mask = new();
            using Mat parts = new();
            Cv2.Compare(key, value, mask, CmpTypes.EQ);
            int count = Cv2.ConnectedComponents(mask, parts, PixelConnectivity.Connectivity8, MatType.CV_32S);
            // The parts are 1..count-1; shifted past the objects of the values before.
            using Mat shifted = new();
            Cv2.Add(parts, Scalar.All(next), shifted, mask);
            shifted.CopyTo(labels, mask);
            next += count - 1;
        }
        return labels;
    }

    /// <summary>One int per pixel: the value of a gray image, B + 256 G + 65536 R of a colour one (alpha ignored).</summary>
    private static Mat Keys(Mat raw)
    {
        var key = new Mat();
        if (raw.Channels() == 1)
        {
            raw.ConvertTo(key, MatType.CV_32S);
            return key;
        }
        if (raw.Depth() != MatType.CV_8U)
        {
            throw new InvalidOperationException("A colour ground truth image must have 8 bits per channel (or save the labels as a gray image).");
        }
        Mat[] channels = Cv2.Split(raw);
        try
        {
            channels[0].ConvertTo(key, MatType.CV_32S);
            using Mat green = new(), red = new();
            channels[1].ConvertTo(green, MatType.CV_32S, 256);
            channels[2].ConvertTo(red, MatType.CV_32S, 65536);
            Cv2.Add(key, green, key);
            Cv2.Add(key, red, key);
            return key;
        }
        finally
        {
            foreach (Mat channel in channels)
            {
                channel.Dispose();
            }
        }
    }

    private static int[] DistinctPositive(Mat key)
    {
        Mat continuous = MatGuards.Continuous(key, out Mat? copy);
        try
        {
            var values = new HashSet<int>();
            foreach (int value in continuous.AsSpan<int>())
            {
                if (value > 0)
                {
                    values.Add(value);
                }
            }
            return values.Order().ToArray();
        }
        finally
        {
            copy?.Dispose();
        }
    }
}
