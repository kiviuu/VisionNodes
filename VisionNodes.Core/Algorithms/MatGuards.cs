using OpenCvSharp;

namespace VisionNodes.Core.Algorithms;

/// <summary>Small helpers for code that reads Mat memory directly through spans.</summary>
internal static class MatGuards
{
    /// <summary>
    /// Returns <paramref name="mat"/> itself when its pixels form one continuous block, otherwise a
    /// continuous copy in <paramref name="copy"/> (which the caller must dispose; null if not needed).
    /// </summary>
    /// <remarks>
    /// Mat.AsSpan returns an EMPTY span for a non-continuous Mat (e.g. a ROI / ColRange view),
    /// so code iterating that span would silently process nothing. Every span-based algorithm
    /// goes through this method first.
    /// </remarks>
    public static Mat Continuous(Mat mat, out Mat? copy)
    {
        if (mat.IsContinuous())
        {
            copy = null;
            return mat;
        }
        copy = mat.Clone(); // Clone always allocates one continuous block
        return copy;
    }

    public static void RequireType(Mat mat, MatType expected, string paramName)
    {
        if (mat.Type() != expected)
        {
            throw new ArgumentException($"Expected {expected}, got {mat.Type()}.", paramName);
        }
    }
}
