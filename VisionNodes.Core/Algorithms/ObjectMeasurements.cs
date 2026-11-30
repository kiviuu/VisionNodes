using OpenCvSharp;

namespace VisionNodes.Core.Algorithms;

/// <summary>Area and perimeter of every object in a label map (index = label; index 0 is unused).</summary>
public sealed record ObjectMeasurementResult(long[] Area, long[] Perimeter)
{
    /// <summary>Labels that actually occur in the image (label ids may have gaps).</summary>
    public IEnumerable<int> Labels => Enumerable.Range(1, Area.Length - 1).Where(label => Area[label] > 0);

    public int Count => Labels.Count();
}

/// <summary>
/// Own measurement of objects in a label map: area and perimeter in pixels, in one pass.
/// </summary>
/// <remarks>
/// <para>
/// AREA = number of pixels of the object. (cv::contourArea would give the area of the polygon
/// through the boundary pixel CENTRES, which is smaller by roughly half the perimeter; a single
/// pixel has contour area 0. For pixel images the pixel count is the natural definition.)
/// </para>
/// <para>
/// PERIMETER = number of BOUNDARY pixels: object pixels with at least one 4-neighbour (up, down,
/// left, right) that is not part of the object, or that lie on the image border (the object is
/// cut off there). This is the simplest digital perimeter and the one most often used in courses.
/// It is not the Euclidean length: for a diagonal edge it counts one pixel per step, whereas the
/// true length is sqrt(2) per step. cv::arcLength on a contour approximates the Euclidean length better.
/// </para>
/// </remarks>
public static class ObjectMeasurements
{
    public static ObjectMeasurementResult Measure(Mat labels)
    {
        MatGuards.RequireType(labels, MatType.CV_32SC1, nameof(labels));

        Mat source = MatGuards.Continuous(labels, out Mat? copy);
        try
        {
            Cv2.MinMaxLoc(source, out double _, out double maxLabel);
            int size = Math.Max((int)maxLabel, 0) + 1;
            var area = new long[size];
            var perimeter = new long[size];

            int width = source.Cols;   // read once: every Cols/Rows access is a native call
            int height = source.Rows;
            ReadOnlySpan<int> ids = source.AsSpan<int>();

            for (int y = 0; y < height; y++)
            {
                int row = y * width; // index of the first pixel of this row in the flat span
                for (int x = 0; x < width; x++)
                {
                    int id = ids[row + x];
                    if (id <= 0)
                    {
                        continue; // background (0) or watershed boundary (-1)
                    }
                    area[id]++;

                    bool onBoundary =
                        x == 0 || x == width - 1 || y == 0 || y == height - 1 ||
                        ids[row + x - 1] != id ||      // left
                        ids[row + x + 1] != id ||      // right
                        ids[row - width + x] != id ||  // up
                        ids[row + width + x] != id;    // down
                    // "||" short-circuits: when x == 0 the "left" index (which would be invalid)
                    // is never evaluated. The order of the conditions is what makes this safe.
                    if (onBoundary)
                    {
                        perimeter[id]++;
                    }
                }
            }
            return new ObjectMeasurementResult(area, perimeter);
        }
        finally
        {
            copy?.Dispose();
        }
    }
}
