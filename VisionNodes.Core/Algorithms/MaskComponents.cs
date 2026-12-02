using OpenCvSharp;

namespace VisionNodes.Core.Algorithms;

/// <summary>Questions about the separate objects (connected white areas) of a 0/255 mask.</summary>
public static class MaskComponents
{
    /// <summary>
    /// Which of <paramref name="points"/> lie in the same object of <paramref name="mask"/> as pixel
    /// (<paramref name="x"/>, <paramref name="y"/>)? Returns their indexes; empty when that pixel is background
    /// or outside the mask.
    /// </summary>
    /// <remarks>
    /// Used to remove a region by clicking it: the seeds inside the clicked orange area are the ones that grew it.
    /// 8-connected, so a region that hangs together only diagonally still counts as one.
    /// </remarks>
    public static List<int> PointsInComponentAt(Mat mask, int x, int y, IReadOnlyList<(int X, int Y)> points)
    {
        ArgumentNullException.ThrowIfNull(mask);
        ArgumentNullException.ThrowIfNull(points);
        if (mask.Type() != MatType.CV_8UC1)
        {
            throw new ArgumentException($"Expected a CV_8UC1 mask, got {mask.Type()}.", nameof(mask));
        }
        if (!Inside(mask, x, y) || mask.At<byte>(y, x) == 0)
        {
            return [];
        }

        // Flood fill from the clicked pixel over pixels with EXACTLY its value (both tolerances 0) = the whole
        // object. MaskOnly: the mask itself is not touched (it is borrowed); the object is marked in
        // "component", which FloodFill wants 2 pixels larger than the image.
        using var component = new Mat(mask.Rows + 2, mask.Cols + 2, MatType.CV_8UC1, Scalar.All(0));
        var flags = (FloodFillFlags)(8 | (255 << 8) | (int)FloodFillFlags.MaskOnly);
        Cv2.FloodFill(mask, component, new Point(x, y), Scalar.All(0), out Rect _, Scalar.All(0), Scalar.All(0), flags);

        var hits = new List<int>();
        for (int i = 0; i < points.Count; i++)
        {
            (int px, int py) = points[i];
            if (Inside(mask, px, py) && component.At<byte>(py + 1, px + 1) != 0) // +1: the 1-pixel frame
            {
                hits.Add(i);
            }
        }
        return hits;
    }

    private static bool Inside(Mat mask, int x, int y) => x >= 0 && y >= 0 && x < mask.Width && y < mask.Height;
}
