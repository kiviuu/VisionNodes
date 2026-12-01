using System.Globalization;

namespace VisionNodes.Core.Algorithms;

/// <summary>
/// Reads a tone curve typed as "in:out" points, e.g. <c>0:0, 64:32, 192:224, 255:255</c>, and evaluates it.
/// </summary>
/// <remarks>
/// Points are separated by spaces, commas, semicolons or new lines; each point is "input:output", both
/// whole numbers 0..255, with the inputs growing from left to right. Between the points the curve is a
/// straight line; before the first point and after the last it stays flat.
/// </remarks>
internal static class CurveText
{
    private static readonly char[] Separators = [' ', '\t', ',', ';', '\r', '\n'];

    /// <summary>
    /// Parses the text. A user error throws <see cref="FormatException"/> with a message starting with
    /// <paramref name="name"/>; the node shows it (like KernelText).
    /// </summary>
    public static (int In, int Out)[] Parse(string? text, string name)
    {
        string[] items = (text ?? "").Split(Separators, StringSplitOptions.RemoveEmptyEntries);
        if (items.Length < 2)
        {
            throw new FormatException($"{name}: at least two points are needed, e.g. \"0:0, 255:255\".");
        }

        var points = new (int In, int Out)[items.Length];
        for (int i = 0; i < items.Length; i++)
        {
            string[] parts = items[i].Split(':');
            // InvariantCulture: "12" is read the same on every system (no surprises with local number formats).
            if (parts.Length != 2
                || !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int input)
                || !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int output))
            {
                throw new FormatException($"{name}: '{items[i]}' is not a point 'in:out' (two whole numbers, no spaces).");
            }
            if (input is < 0 or > 255 || output is < 0 or > 255)
            {
                throw new FormatException($"{name}: '{items[i]}' - both values must be 0..255.");
            }
            if (i > 0 && input <= points[i - 1].In)
            {
                throw new FormatException($"{name}: the inputs must grow from left to right ('{items[i]}' comes after '{items[i - 1]}').");
            }
            points[i] = (input, output);
        }
        return points;
    }

    /// <summary>The curve's value at <paramref name="level"/> (linear interpolation between the points).</summary>
    public static double Evaluate((int In, int Out)[] points, int level)
    {
        if (level <= points[0].In)
        {
            return points[0].Out;
        }
        for (int i = 1; i < points.Length; i++)
        {
            if (level <= points[i].In)
            {
                (int x0, int y0) = points[i - 1];
                (int x1, int y1) = points[i];
                return y0 + (double)(y1 - y0) * (level - x0) / (x1 - x0);
            }
        }
        return points[^1].Out;
    }
}
