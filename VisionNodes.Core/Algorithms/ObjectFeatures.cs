using OpenCvSharp;
using VisionNodes.Core.Evaluation;

namespace VisionNodes.Core.Algorithms;

/// <summary>
/// Shape features of every object of a label map, as a table (one row per label).
/// </summary>
/// <remarks>
/// <para>
/// Per object, only its bounding box is processed: a small mask "label == k" is cut out (Compare on a ROI),
/// then OpenCV measures it - moments (area, centroid, orientation, elongation, Hu invariants), the contour
/// (perimeter) and its convex hull (solidity). The cost is one pass over the image (LabelRegions) plus the
/// area of the boxes, instead of one full-image pass per object.
/// </para>
/// <para>
/// Features from the second-order central moments mu20, mu02, mu11 (divided by the area): they describe
/// the ellipse with the same spread as the object. Its axes are the eigenvalues
/// l1,2 = ((mu20 + mu02) +- sqrt(4 mu11^2 + (mu20 - mu02)^2)) / 2, its angle 0.5 atan2(2 mu11, mu20 - mu02).
/// </para>
/// </remarks>
public static class ObjectFeatures
{
    public const string Label = "Label";
    public const string Area = "Area";
    public const string Perimeter = "Perimeter";
    public const string CentroidX = "Centroid X";
    public const string CentroidY = "Centroid Y";
    public const string BoxX = "Box X";
    public const string BoxY = "Box Y";
    public const string BoxWidth = "Box width";
    public const string BoxHeight = "Box height";
    public const string EquivalentDiameter = "Equivalent diameter";
    public const string Circularity = "Circularity";
    public const string Solidity = "Solidity";
    public const string Elongation = "Elongation";
    public const string Eccentricity = "Eccentricity";
    public const string Orientation = "Orientation";

    private static readonly string[] BasicColumns =
    [
        Label, Area, Perimeter, CentroidX, CentroidY, BoxX, BoxY, BoxWidth, BoxHeight,
        EquivalentDiameter, Circularity, Solidity, Elongation, Eccentricity, Orientation
    ];

    private static readonly string[] HuColumns = Enumerable.Range(1, 7).Select(i => $"Hu {i}").ToArray();

    /// <summary>The columns of the table, known before measuring anything (e.g. for a CSV header).</summary>
    public static IReadOnlyList<string> Columns(bool huMoments) => huMoments ? [.. BasicColumns, .. HuColumns] : BasicColumns;

    public static MeasurementTable Measure(Mat labels, bool huMoments, CancellationToken cancellationToken = default)
    {
        var rows = new List<IReadOnlyList<double>>();
        using var objectMask = new Mat();
        foreach (LabelRegion region in LabelRegions.Find(labels))
        {
            cancellationToken.ThrowIfCancellationRequested(); // thousands of objects can take a while

            // A ROI is a view into the label map (no copy); Compare writes a small 0/255 mask of this object.
            using (var box = new Mat(labels, region.Box))
            {
                Cv2.Compare(box, Scalar.All(region.Label), objectMask, CmpTypes.EQ);
            }
            rows.Add(MeasureOne(objectMask, region, huMoments));
        }
        return new MeasurementTable(Columns(huMoments), rows);
    }

    private static double[] MeasureOne(Mat mask, LabelRegion region, bool huMoments)
    {
        Rect box = region.Box;
        double area = region.Area; // pixel count, as in Measure objects

        // binaryImage: every non-zero pixel counts as 1, so m00 = pixel count and m10/m00 = mean x.
        Moments m = Cv2.Moments(mask, binaryImage: true);
        double centroidX = box.X + m.M10 / m.M00;
        double centroidY = box.Y + m.M01 / m.M00;

        // External contours of this object (a label may consist of several pieces - then all of them).
        Cv2.FindContours(mask, out Point[][] contours, out HierarchyIndex[] _, RetrievalModes.External,
            ContourApproximationModes.ApproxNone);
        double perimeter = contours.Sum(c => Cv2.ArcLength(c, closed: true));
        double polygonArea = contours.Sum(c => Cv2.ContourArea(c));
        Point[] hull = Cv2.ConvexHull(contours.SelectMany(c => c));
        double hullArea = hull.Length >= 3 ? Cv2.ContourArea(hull) : 0;

        // Circularity 4 pi A / P^2 is 1 for a circle and smaller for any other shape. Both A and P are taken
        // from the SAME polygon (the contour through the boundary pixel centres) - mixing the pixel count
        // with that perimeter would give values above 1 for small objects. Digital circles reach about 0.9.
        double circularity = perimeter > 0 ? 4 * Math.PI * polygonArea / (perimeter * perimeter) : double.NaN;
        double solidity = hullArea > 0 ? polygonArea / hullArea : double.NaN; // 1 = convex, less = notches

        // The ellipse with the same second moments (see the class remarks).
        double a = m.Mu20 / m.M00, b = m.Mu11 / m.M00, c = m.Mu02 / m.M00;
        double common = Math.Sqrt(4 * b * b + (a - c) * (a - c));
        double major = (a + c + common) / 2, minor = (a + c - common) / 2;
        double elongation = minor > 1e-12 ? Math.Sqrt(major / minor) : double.NaN; // axis ratio, 1 = round
        double eccentricity = major > 1e-12 ? Math.Sqrt(1 - minor / major) : double.NaN; // 0 = circle, -> 1 = line
        // Image y points DOWN, so the angle is negated: counter-clockwise from the horizontal, as on paper.
        double orientation = -0.5 * Math.Atan2(2 * b, a - c) * 180 / Math.PI;

        var values = new List<double>
        {
            region.Label, area, perimeter, centroidX, centroidY, box.X, box.Y, box.Width, box.Height,
            Math.Sqrt(4 * area / Math.PI), circularity, solidity, elongation, eccentricity, orientation
        };
        if (huMoments)
        {
            values.AddRange(m.HuMoments()); // 7 values invariant to position, scale and rotation
        }
        return values.ToArray();
    }
}
