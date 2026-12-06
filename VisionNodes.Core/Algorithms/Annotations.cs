using OpenCvSharp;

namespace VisionNodes.Core.Algorithms;

/// <summary>One annotated object: its box, pixel count and (for polygons) its outlines in image coordinates.</summary>
/// <param name="Polygons">Outer outlines, the largest first; empty when only boxes were asked for.</param>
public sealed record AnnotatedObject(Rect Box, int Area, IReadOnlyList<Point[]> Polygons);

/// <summary>An annotated object and its class (0 = the first class of the data set).</summary>
public sealed record ClassedObject(int Class, AnnotatedObject Object);

/// <summary>The objects of a label map as annotations: one per label (&gt; 0), sorted by label.</summary>
public static class Annotations
{
    /// <summary>
    /// The objects of several classes: one label map per class (null = no objects of that class), class by class,
    /// each sorted by label.
    /// </summary>
    public static IReadOnlyList<ClassedObject> Extract(IReadOnlyList<Mat?> labelsPerClass, bool polygons) =>
        Extract(labelsPerClass, Enumerable.Range(0, labelsPerClass.Count).ToList(), polygons);

    /// <summary>
    /// The objects of label maps that each say their class (<paramref name="classOfMap"/>): the class maps plus the
    /// extra layers of corrected objects (<see cref="AnnotationCorrections.Apply"/>), map by map.
    /// </summary>
    public static IReadOnlyList<ClassedObject> Extract(IReadOnlyList<Mat?> maps, IReadOnlyList<int> classOfMap, bool polygons)
    {
        var objects = new List<ClassedObject>();
        for (int i = 0; i < maps.Count; i++)
        {
            if (maps[i] is { } labels)
            {
                int c = classOfMap[i];
                objects.AddRange(Extract(labels, polygons).Select(o => new ClassedObject(c, o)));
            }
        }
        return objects;
    }

    /// <summary>The colour of a class in the preview (BGR); the classes take turns through these.</summary>
    public static readonly Scalar[] ClassColours =
    [
        new(0, 165, 255),  // orange
        new(255, 128, 0),  // blue
        new(0, 200, 0),    // green
        new(200, 0, 200),  // magenta
        new(0, 220, 220),  // yellow
        new(220, 220, 0),  // cyan
        new(80, 80, 255),  // red
        new(255, 255, 255) // white
    ];

    /// <summary>
    /// The picture with what a data set gets for it: every object's box - or the outline(s) written for it - and
    /// its class name, one colour per class.
    /// </summary>
    /// <param name="allOutlines">Draw every outline of an object (COCO writes them all), or only the largest (YOLO).</param>
    /// <param name="result">A colour (BGR) copy of <paramref name="image"/> with the drawing.</param>
    /// <param name="caption">A line in the top left corner (a classification data set: the image's class); null = none.</param>
    public static void Draw(Mat image, IReadOnlyList<ClassedObject> objects, IReadOnlyList<string> classNames, bool polygons,
        bool allOutlines, Mat result, string? caption = null)
    {
        switch (image.Channels())
        {
            case 1:
                Cv2.CvtColor(image, result, ColorConversionCodes.GRAY2BGR);
                break;
            case 4:
                Cv2.CvtColor(image, result, ColorConversionCodes.BGRA2BGR);
                break;
            default:
                image.CopyTo(result);
                break;
        }
        // Lines and letters grow with the picture: 1 px on a small image, 4 px on a 1000 px one.
        int thickness = Math.Max(1, Math.Min(result.Width, result.Height) / 250);
        double fontScale = 0.4 * thickness;
        int textThickness = Math.Max(1, thickness / 2);
        foreach (ClassedObject classed in objects)
        {
            Scalar colour = ClassColours[classed.Class % ClassColours.Length];
            AnnotatedObject o = classed.Object;
            if (polygons)
            {
                Cv2.Polylines(result, allOutlines ? o.Polygons : [o.Polygons[0]], isClosed: true, colour, thickness);
            }
            else
            {
                Cv2.Rectangle(result, o.Box, colour, thickness);
            }
            // The name above the box, or below it when there is no room above.
            int y = o.Box.Y >= 12 * thickness ? o.Box.Y - 3 * thickness : o.Box.Y + o.Box.Height + 11 * thickness;
            string name = classed.Class < classNames.Count ? classNames[classed.Class] : $"class {classed.Class}";
            Cv2.PutText(result, name, new Point(o.Box.X, y), HersheyFonts.HersheySimplex, fontScale, colour, textThickness);
        }
        if (caption is not null)
        {
            Caption(result, caption);
        }
    }

    /// <summary>White text with a black edge in the top left corner - readable on any picture.</summary>
    public static void Caption(Mat image, string text)
    {
        int thickness = Math.Max(1, Math.Min(image.Width, image.Height) / 250);
        var origin = new Point(4 * thickness, 16 * thickness);
        double scale = 0.5 * thickness;
        Cv2.PutText(image, text, origin, HersheyFonts.HersheySimplex, scale, Scalar.Black, thickness + 2);
        Cv2.PutText(image, text, origin, HersheyFonts.HersheySimplex, scale, Scalar.White, thickness);
    }

    /// <summary>
    /// Douglas-Peucker tolerance in pixels: a polygon may leave the pixel outline by at most this much. 1 px removes
    /// the staircase points of every straight-ish edge (files several times smaller) and is below the accuracy of
    /// any hand-made or automatic mask.
    /// </summary>
    public const double PolygonTolerance = 1.0;

    public static IReadOnlyList<AnnotatedObject> Extract(Mat labels, bool polygons)
    {
        IReadOnlyList<LabelRegion> regions = LabelRegions.Find(labels);
        var objects = new List<AnnotatedObject>(regions.Count);
        foreach (LabelRegion region in regions)
        {
            objects.Add(new AnnotatedObject(region.Box, region.Area, polygons ? Outlines(labels, region) : []));
        }
        return objects;
    }

    /// <summary>
    /// The outer outlines of one label, found by OpenCV inside its box only (a small mask per object instead of a
    /// full-size one). Holes are not written: YOLO has no way to describe them, and COCO tools fill polygons anyway.
    /// </summary>
    private static IReadOnlyList<Point[]> Outlines(Mat labels, LabelRegion region)
    {
        using Mat roi = new Mat(labels, region.Box);
        using Mat mask = new Mat();
        Cv2.Compare(roi, new Scalar(region.Label), mask, CmpTypes.EQ);
        // Offset: the points come back in image coordinates, not relative to the box.
        Cv2.FindContours(mask, out Point[][] contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxNone,
            new Point(region.Box.X, region.Box.Y));

        List<Point[]> outlines = contours
            .Select(contour => Cv2.ApproxPolyDP(contour, PolygonTolerance, closed: true))
            .Where(polygon => polygon.Length >= 3)
            .OrderByDescending(polygon => Cv2.ContourArea(polygon))
            .ToList();
        if (outlines.Count == 0)
        {
            // A line or a single pixel has no area as a polygon: its box (as four corners) stands in for it.
            Rect box = region.Box;
            outlines.Add([new Point(box.Left, box.Top), new Point(box.Right, box.Top), new Point(box.Right, box.Bottom), new Point(box.Left, box.Bottom)]);
        }
        return outlines;
    }
}
