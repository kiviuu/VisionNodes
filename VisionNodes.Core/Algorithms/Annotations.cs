using OpenCvSharp;

namespace VisionNodes.Core.Algorithms;

/// <summary>One annotated object: its box, pixel count and (for polygons) its outlines in image coordinates.</summary>
/// <param name="Polygons">Outer outlines, the largest first; empty when only boxes were asked for.</param>
public sealed record AnnotatedObject(Rect Box, int Area, IReadOnlyList<Point[]> Polygons);

/// <summary>The objects of a label map as annotations: one per label (&gt; 0), sorted by label.</summary>
public static class Annotations
{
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
