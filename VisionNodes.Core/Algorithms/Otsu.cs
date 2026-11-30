using OpenCvSharp;

namespace VisionNodes.Core.Algorithms;

/// <summary>
/// Own implementation of Otsu's method (N. Otsu, 1979), to compare with OpenCV's THRESH_OTSU.
/// </summary>
/// <remarks>
/// <para>
/// Idea: try every threshold t and split the pixels into a background class (values &lt;= t)
/// and a foreground class (values &gt; t). Pick the t for which the two classes are best separated,
/// i.e. the BETWEEN-class variance is largest:
/// <code>
/// sigma_b^2(t) = q1(t) * q2(t) * (mu1(t) - mu2(t))^2
///   q1, q2   - fraction of pixels in each class (class probabilities)
///   mu1, mu2 - mean intensity of each class
/// </code>
/// Maximising the between-class variance is equivalent to minimising the variance INSIDE the
/// classes, because the two always add up to the total variance of the image, which does not
/// depend on t. The between-class form is used because it can be updated in O(1) per t.
/// </para>
/// <para>
/// Complexity: one pass over the pixels to build the histogram (O(pixels)), then one pass over
/// the 256 histogram bins. The per-pixel work is the histogram, the "Otsu" part is tiny.
/// </para>
/// </remarks>
public static class Otsu
{
    private const double FloatEpsilon = 1.1920929e-7; // C's FLT_EPSILON


    /// <summary>Computes the Otsu threshold of an 8-bit single-channel image.</summary>
    public static int ComputeThreshold(Mat gray)
    {
        Span<int> histogram = stackalloc int[256]; // 1 KB on the stack, no heap allocation
        Histogram.Compute8U(gray, histogram);
        return ComputeThreshold(histogram);
    }

    /// <summary>
    /// Computes the Otsu threshold from a 256-bin histogram.
    /// Pixels with value &gt; threshold are foreground (same convention as OpenCV's THRESH_BINARY).
    /// </summary>
    /// <returns>The threshold; 0 when the image has a single value (nothing to separate).</returns>
    public static int ComputeThreshold(ReadOnlySpan<int> histogram)
    {
        if (histogram.Length != 256)
        {
            throw new ArgumentException("Expected a 256-bin histogram.", nameof(histogram));
        }

        long total = 0;
        double weightedSum = 0; // sum of i * h[i] over all bins
        for (int i = 0; i < 256; i++)
        {
            total += histogram[i];
            weightedSum += (double)i * histogram[i];
        }
        if (total == 0)
        {
            return 0;
        }
        double globalMean = weightedSum / total;

        double q1 = 0;      // probability of the background class (values 0..t)
        double sum1 = 0;    // sum of i * p(i) over the background class
        double bestVariance = 0;
        int bestThreshold = 0;

        for (int t = 0; t < 256; t++)
        {
            double p = (double)histogram[t] / total;
            q1 += p;
            sum1 += t * p;
            double q2 = 1 - q1;

            // One class (almost) empty: no separation, skip. The epsilon guards against q2 being
            // 1e-17 instead of exactly 0 because of floating-point rounding. Its value is float
            // epsilon (FLT_EPSILON), the same one OpenCV uses, so both skip the same thresholds.
            if (q1 < FloatEpsilon || q2 < FloatEpsilon)
            {
                continue;
            }

            double mu1 = sum1 / q1;
            double mu2 = (globalMean - sum1) / q2;
            double variance = q1 * q2 * (mu1 - mu2) * (mu1 - mu2);

            // Strict ">": on a tie (several t give the same separation, e.g. an empty gap between
            // two peaks) the FIRST one wins - the same choice OpenCV makes.
            if (variance > bestVariance)
            {
                bestVariance = variance;
                bestThreshold = t;
            }
        }
        return bestThreshold;
    }
}

/// <summary>Histogram helpers working directly on Mat memory.</summary>
public static class Histogram
{
    /// <summary>Counts pixel values of an 8-bit single-channel image into 256 bins.</summary>
    public static void Compute8U(Mat gray, Span<int> histogram)
    {
        if (gray.Type() != MatType.CV_8UC1)
        {
            throw new ArgumentException($"Expected CV_8UC1, got {gray.Type()}.", nameof(gray));
        }
        if (histogram.Length != 256)
        {
            throw new ArgumentException("Expected 256 bins.", nameof(histogram));
        }
        histogram.Clear();

        // A sub-matrix (ROI) is not continuous: its rows are separate pieces of a larger buffer.
        // AsSpan would then SILENTLY return an empty span and we would count nothing, so copy
        // such a Mat into one continuous block first. (Our nodes always produce continuous Mats.)
        Mat source = gray;
        Mat? copy = null;
        try
        {
            if (!gray.IsContinuous())
            {
                copy = gray.Clone();
                source = copy;
            }

            // Span<byte> over the native pixel buffer: no copy into a managed array and bounds-checked
            // access, almost as fast as raw pointers but without "unsafe" code.
            ReadOnlySpan<byte> pixels = source.AsSpan<byte>();
            foreach (byte value in pixels)
            {
                histogram[value]++;
            }
        }
        finally
        {
            copy?.Dispose();
        }
    }
}
