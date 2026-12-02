using System.Globalization;

namespace VisionNodes.Core.Algorithms;

/// <summary>
/// A list of image points typed as text: <c>120,45; 300,80</c> - "x,y" pairs separated by ';' or new lines.
/// Used for parameters that hold any number of points (the seeds of region growing).
/// </summary>
/// <remarks>
/// Why text and not a list type: node parameters are double, int, bool, string or enum - simple to show in
/// the panel, to save in JSON and to compare for undo. A string keeps all of that working for free, and the
/// user can still read and edit the points by hand.
/// </remarks>
internal static class PointListText
{
    private static readonly char[] PointSeparators = [';', '\n'];

    /// <summary>
    /// Parses the text; empty text = no points. A user error throws <see cref="FormatException"/> with a
    /// message starting with <paramref name="name"/>, which the node shows.
    /// </summary>
    public static List<(int X, int Y)> Parse(string? text, string name)
    {
        var points = new List<(int X, int Y)>();
        // TrimEntries: " 120, 45 " and "120,45\r" (Windows line ends) are read like "120,45".
        foreach (string item in (text ?? "").Split(PointSeparators,
                     StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string[] parts = item.Split(',', StringSplitOptions.TrimEntries);
            if (parts.Length != 2
                || !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int x)
                || !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int y))
            {
                throw new FormatException($"{name}: '{item}' is not a point 'x,y' (two whole numbers).");
            }
            points.Add((x, y));
        }
        return points;
    }

    /// <summary>The text for a list of points: [(5,7), (9,2)] -> "5,7; 9,2"; no points -> "".</summary>
    public static string Format(IEnumerable<(int X, int Y)> points) =>
        // Invariant: the text is data (saved in the project), so it must not depend on the system's culture.
        string.Join("; ", points.Select(p => string.Create(CultureInfo.InvariantCulture, $"{p.X},{p.Y}")));
}
