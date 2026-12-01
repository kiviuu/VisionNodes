using OpenCvSharp;

namespace VisionNodes.Core.Algorithms;

/// <summary>One object of a label map: its number, pixel count and bounding box.</summary>
public readonly record struct LabelRegion(int Label, int Area, Rect Box);

/// <summary>
/// Pixel count and bounding box of every label (> 0) of a label map, in ONE pass over the image.
/// </summary>
/// <remarks>
/// <para>
/// Why own code: OpenCV's connectedComponentsWithStats gives exactly these statistics, but only for a
/// MASK that it labels itself. For an existing label map (Watershed, or labels changed by Filter objects)
/// there is no OpenCV function. This is bookkeeping, not image processing: one loop over the pixels that
/// updates a counter and a min/max box per label. Everything per object afterwards is OpenCV again.
/// </para>
/// <para>Labels &lt;= 0 (background 0, watershed border -1) are not objects and are skipped.</para>
/// </remarks>
public static class LabelRegions
{
    /// <returns>Regions sorted by label.</returns>
    public static IReadOnlyList<LabelRegion> Find(Mat labels)
    {
        MatGuards.RequireType(labels, MatType.CV_32SC1, nameof(labels));
        Mat source = MatGuards.Continuous(labels, out Mat? copy);
        try
        {
            int rows = source.Rows, cols = source.Cols;
            // Dictionary, not an array indexed by label: watershed labels come from the seeds and do not
            // have to be 1..N without gaps.
            var stats = new Dictionary<int, (int Area, int MinX, int MinY, int MaxX, int MaxY)>();
            ReadOnlySpan<int> pixels = source.AsSpan<int>();

            for (int y = 0; y < rows; y++)
            {
                // One row at a time: x and y come from the loops, no division per pixel.
                ReadOnlySpan<int> row = pixels.Slice(y * cols, cols);
                for (int x = 0; x < cols; x++)
                {
                    int label = row[x];
                    if (label <= 0)
                    {
                        continue;
                    }
                    stats[label] = stats.TryGetValue(label, out var s)
                        ? (s.Area + 1, Math.Min(s.MinX, x), Math.Min(s.MinY, y), Math.Max(s.MaxX, x), Math.Max(s.MaxY, y))
                        : (1, x, y, x, y);
                }
            }

            return stats
                .OrderBy(pair => pair.Key)
                .Select(pair => new LabelRegion(pair.Key, pair.Value.Area,
                    new Rect(pair.Value.MinX, pair.Value.MinY, pair.Value.MaxX - pair.Value.MinX + 1, pair.Value.MaxY - pair.Value.MinY + 1)))
                .ToList();
        }
        finally
        {
            copy?.Dispose();
        }
    }
}
