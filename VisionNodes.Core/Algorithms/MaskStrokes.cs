using System.Globalization;
using System.Text;
using OpenCvSharp;

namespace VisionNodes.Core.Algorithms;

/// <summary>One drag of the brush: paint (white) or erase (black), its radius, and the pixels the mouse went through.</summary>
public sealed record MaskStroke(bool Erase, int Radius, IReadOnlyList<(int X, int Y)> Points);

/// <summary>
/// A hand-painted mask as text - the Draw mask node's Strokes parameter: "+8: 10,20 12,24 15,30; -4: 40,40" =
/// a paint stroke of radius 8 through three points, then an erase stroke of radius 4 at one point.
/// </summary>
/// <remarks>
/// <para>
/// Strokes, not pixels: the text is small, saved in the project as it is, readable in a diff, undoable step by step
/// (one stroke = one edit), and drawn again the same way by the exported script - OpenCV's line and circle are the same
/// functions in Python, so the mask is identical to the pixel.
/// </para>
/// <para>
/// A stroke is a thick line through its points with round ends (a circle at every point): what a round brush leaves.
/// The strokes are drawn in order, so an erase stroke removes what earlier strokes painted. Points may lie outside
/// the image (a stroke over the edge) - OpenCV clips them.
/// </para>
/// </remarks>
public static class MaskStrokes
{
    public const int MaxRadius = 1000;

    /// <exception cref="FormatException">What is wrong, in words for the user.</exception>
    public static IReadOnlyList<MaskStroke> Parse(string? text)
    {
        var strokes = new List<MaskStroke>();
        string[] parts = (text ?? "").Split(';');
        for (int i = 0; i < parts.Length; i++)
        {
            string part = parts[i].Trim();
            if (part.Length == 0)
            {
                continue;
            }
            int colon = part.IndexOf(':');
            if (colon < 2 || part[0] is not ('+' or '-')
                || !int.TryParse(part.AsSpan(1, colon - 1), NumberStyles.None, CultureInfo.InvariantCulture, out int radius)
                || radius is < 1 or > MaxRadius)
            {
                throw new FormatException($"Stroke {i + 1} must start with + (paint) or - (erase), a radius of 1 to {MaxRadius} and a colon, e.g. \"+8: 10,20 12,24\".");
            }
            var points = new List<(int X, int Y)>();
            foreach (string point in part[(colon + 1)..].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            {
                string[] xy = point.Split(',');
                if (xy.Length != 2
                    || !int.TryParse(xy[0], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int x)
                    || !int.TryParse(xy[1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int y))
                {
                    throw new FormatException($"Stroke {i + 1}: \"{point}\" is not a point \"x,y\" (whole pixels).");
                }
                points.Add((x, y));
            }
            if (points.Count == 0)
            {
                throw new FormatException($"Stroke {i + 1} has no points.");
            }
            strokes.Add(new MaskStroke(part[0] == '-', radius, points));
        }
        return strokes;
    }

    /// <summary>The text of one stroke ("+8: 10,20 12,24").</summary>
    public static string Format(MaskStroke stroke)
    {
        var text = new StringBuilder();
        text.Append(stroke.Erase ? '-' : '+').Append(stroke.Radius.ToString(CultureInfo.InvariantCulture)).Append(':');
        foreach ((int x, int y) in stroke.Points)
        {
            text.Append(' ').Append(x.ToString(CultureInfo.InvariantCulture)).Append(',').Append(y.ToString(CultureInfo.InvariantCulture));
        }
        return text.ToString();
    }

    /// <summary>The strokes text with one more stroke at its end.</summary>
    public static string Append(string? text, MaskStroke stroke)
    {
        string current = (text ?? "").Trim().TrimEnd(';').TrimEnd();
        return current.Length == 0 ? Format(stroke) : $"{current}; {Format(stroke)}";
    }

    /// <summary>
    /// The points of a drag, thinned out: a point only when the mouse has moved by at least a third of the radius since
    /// the last one kept (and always the last point). The thick line between them covers the same area; the text stays
    /// short even for a slow, long drag.
    /// </summary>
    public static IReadOnlyList<(int X, int Y)> Thin(IReadOnlyList<(int X, int Y)> path, int radius)
    {
        if (path.Count <= 2)
        {
            return path.ToList();
        }
        double step = Math.Max(1, radius / 3.0);
        var kept = new List<(int X, int Y)> { path[0] };
        for (int i = 1; i < path.Count - 1; i++)
        {
            (int lastX, int lastY) = kept[^1];
            if (Math.Sqrt(Math.Pow(path[i].X - lastX, 2) + Math.Pow(path[i].Y - lastY, 2)) >= step)
            {
                kept.Add(path[i]);
            }
        }
        if (kept[^1] != path[^1])
        {
            kept.Add(path[^1]);
        }
        return kept;
    }

    /// <summary>
    /// Draws the strokes into a 0 / 255 mask (CV_8UC1), in order. Mirrored by the exported script
    /// (PythonHelpers: _draw_mask): the same lines, then the same circles.
    /// </summary>
    public static void Draw(Mat mask, IReadOnlyList<MaskStroke> strokes)
    {
        foreach (MaskStroke stroke in strokes)
        {
            Scalar colour = Scalar.All(stroke.Erase ? 0 : 255);
            int thickness = 2 * stroke.Radius + 1; // the width of a circle of that radius
            for (int i = 1; i < stroke.Points.Count; i++)
            {
                Cv2.Line(mask, Point(stroke.Points[i - 1]), Point(stroke.Points[i]), colour, thickness);
            }
            foreach ((int X, int Y) point in stroke.Points)
            {
                Cv2.Circle(mask, Point(point), stroke.Radius, colour, -1);
            }
        }
    }

    private static Point Point((int X, int Y) p) => new(p.X, p.Y);
}
