using System.Runtime.InteropServices;
using OpenCvSharp;

namespace VisionNodes.Core.Algorithms;

/// <summary>
/// Picks ONE object of a label map: the largest, or the one nearest to the middle of the image - for pictures that
/// show one thing, roughly centred (a skin lesion, a cell in a crop, a part on a conveyor), where every other object
/// is a false find.
/// </summary>
/// <remarks>
/// OpenCV has no such call (connectedComponentsWithStats needs a MASK, but a label map can hold touching objects,
/// e.g. from Watershed), so this is one pass over the pixels. Only labels > 0 are objects: 0 is the background,
/// -1 a watershed border.
/// </remarks>
public static class LabelPicker
{
    /// <summary>The label of the chosen object; 0 when the map has no object.</summary>
    /// <param name="labels">CV_32SC1 label map.</param>
    /// <param name="nearestToCentre">
    /// False: the most pixels (tie: the lower label). True: the smallest distance from the middle of the image to
    /// the object's closest pixel - 0 for an object covering the middle (tie: more pixels, then the lower label).
    /// </param>
    public static int Pick(Mat labels, bool nearestToCentre)
    {
        ArgumentNullException.ThrowIfNull(labels);
        MatGuards.RequireType(labels, MatType.CV_32SC1, nameof(labels));
        Mat block = MatGuards.Continuous(labels, out Mat? copy);
        using (copy)
        {
            return Pick(block.AsSpan<int>(), block.Rows, block.Cols, nearestToCentre);
        }
    }

    private static int Pick(ReadOnlySpan<int> ids, int rows, int cols, bool nearestToCentre)
    {
        // Per label: pixel count and the smallest squared distance. The label map can hold any numbers (not only
        // 1..n), so a dictionary, not an array indexed by label.
        var objects = new Dictionary<int, (long Area, long Distance)>();

        // Doubled coordinates keep the middle on the integer grid: for 4 columns it is x = 1.5 -> 2x - 3 = 0.
        // Integers -> exact, so the C# and the exported Python pick the same object on every tie.
        for (int y = 0; y < rows; y++)
        {
            long dy = 2L * y - (rows - 1);
            int row = y * cols;
            int x = 0;
            while (x < cols)
            {
                int label = ids[row + x];
                if (label <= 0)
                {
                    x++;
                    continue;
                }
                // A run of the same label is one dictionary update instead of one per pixel.
                int start = x;
                while (x < cols && ids[row + x] == label)
                {
                    x++;
                }
                // The run's pixel nearest to the middle column (doubled: middle = cols - 1): an end of the run when
                // the run lies to one side; otherwise the middle itself (0), or half a pixel (1) for an even width.
                long middle = cols - 1, left = 2L * start, right = 2L * (x - 1);
                long dx = left > middle ? left - middle : right < middle ? middle - right : middle % 2;
                long distance = dx * dx + dy * dy;

                ref (long Area, long Distance) entry =
                    ref CollectionsMarshal.GetValueRefOrAddDefault(objects, label, out bool exists);
                entry = exists
                    ? (entry.Area + (x - start), Math.Min(entry.Distance, distance))
                    : (x - start, distance);
            }
        }

        int best = 0;
        (long Area, long Distance) bestEntry = default;
        foreach ((int label, (long Area, long Distance) entry) in objects)
        {
            if (best == 0 || Better(entry, label, bestEntry, best, nearestToCentre))
            {
                best = label;
                bestEntry = entry;
            }
        }
        return best;
    }

    private static bool Better((long Area, long Distance) a, int labelA, (long Area, long Distance) b, int labelB, bool nearest)
    {
        if (nearest && a.Distance != b.Distance)
        {
            return a.Distance < b.Distance;
        }
        return a.Area != b.Area ? a.Area > b.Area : labelA < labelB;
    }
}
