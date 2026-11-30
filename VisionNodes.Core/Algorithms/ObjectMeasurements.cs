using OpenCvSharp;

namespace VisionNodes.Core.Algorithms;

/// <summary>Measurements of one object of a mask.</summary>
/// <param name="Area">Number of pixels of the object (holes are not counted).</param>
/// <param name="Perimeter">Length of the outer contour in pixels (cv::arcLength).</param>
public readonly record struct ObjectMeasurement(int Area, double Perimeter);

/// <summary>
/// Measures every object (8-connected component) of a binary mask using OpenCV only.
/// </summary>
/// <remarks>
/// <para>
/// AREA comes from cv::connectedComponentsWithStats: the pixel count of the component.
/// (cv::contourArea would instead give the area of the polygon through the boundary pixel
/// CENTRES - smaller by roughly half the perimeter; a one-pixel object would have area 0.)
/// </para>
/// <para>
/// PERIMETER is cv::arcLength of the OUTER contour from cv::findContours (holes do not add to it).
/// The contour runs through the centres of the boundary pixels, so a straight step counts 1 and a
/// diagonal step counts sqrt(2) - a good approximation of the real length. Consequence: a single
/// pixel has perimeter 0 and a 3x3 square has perimeter 8 (a square of side 2 between pixel centres).
/// </para>
/// <para>
/// Pairing contours with components: every contour point lies ON the object, so the label under the
/// first contour point tells which component the contour belongs to. Both use 8-connectivity
/// (findContours always does), so there is exactly one outer contour per component.
/// </para>
/// </remarks>
public static class ObjectMeasurements
{
    public static IReadOnlyList<ObjectMeasurement> Measure(Mat mask)
    {
        MatGuards.RequireType(mask, MatType.CV_8UC1, nameof(mask));

        using var labels = new Mat();
        using var stats = new Mat();
        using var centroids = new Mat();
        int labelCount = Cv2.ConnectedComponentsWithStats(mask, labels, stats, centroids,
            PixelConnectivity.Connectivity8, MatType.CV_32S);
        stats.GetArray(out int[] table);
        int columns = stats.Cols;

        // External = outer contours only; ApproxNone = keep every boundary point (exact length).
        Cv2.FindContours(mask, out Point[][] contours, out HierarchyIndex[] _,
            RetrievalModes.External, ContourApproximationModes.ApproxNone);

        var perimeterByLabel = new double[labelCount];
        foreach (Point[] contour in contours)
        {
            int label = labels.At<int>(contour[0].Y, contour[0].X);
            perimeterByLabel[label] = Cv2.ArcLength(contour, closed: true);
        }

        var result = new List<ObjectMeasurement>(labelCount - 1);
        for (int label = 1; label < labelCount; label++) // label 0 = background
        {
            int area = table[label * columns + (int)ConnectedComponentsTypes.Area];
            result.Add(new ObjectMeasurement(area, perimeterByLabel[label]));
        }
        return result;
    }
}
