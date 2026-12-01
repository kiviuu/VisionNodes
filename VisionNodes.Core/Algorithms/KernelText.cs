using System.Globalization;

namespace VisionNodes.Core.Algorithms;

/// <summary>
/// Reads a small matrix (a convolution kernel, a hit-or-miss template) typed by the user as text.
/// </summary>
/// <remarks>
/// Accepted forms - all of them give the same 3 x 3 matrix:
/// <code>
/// 0 -1 0            0 -1 0; -1 5 -1; 0 -1 0        [0 -1 0; -1 5 -1; 0 -1 0]
/// -1 5 -1
/// 0 -1 0            0 -1 0 -1 5 -1 0 -1 0   (one line with 9, 25, 49... values = a square, row by row)
/// </code>
/// Rows: new lines or ';' (as in MATLAB). Values: spaces, tabs or commas. Brackets are ignored.
/// Kernels do not have to be square: "1 0 -1" is 1 x 3, "1; 0; -1" is 3 x 1.
/// Numbers use a dot as the decimal separator on every system ("0.5", not "0,5" - the comma
/// already separates values).
/// </remarks>
internal static class KernelText
{
    private static readonly char[] RowSeparators = ['\n', ';'];
    private static readonly char[] ValueSeparators = [' ', '\t', ',', '\r', '[', ']'];

    /// <summary>
    /// Parses the text into a matrix [row, column] with an ODD number of rows and of columns, so that the
    /// matrix has a centre pixel. A user error throws <see cref="FormatException"/> with a message that
    /// starts with <paramref name="name"/>; the node shows it.
    /// </summary>
    public static double[,] Parse(string? text, string name)
    {
        List<string[]> rows = (text ?? "")
            .Split(RowSeparators)
            .Select(row => row.Split(ValueSeparators, StringSplitOptions.RemoveEmptyEntries))
            .Where(row => row.Length > 0) // empty lines, a trailing ';'
            .ToList();

        if (rows.Count == 0)
        {
            throw new FormatException($"{name} is empty.");
        }

        // Everything in one row with a square number of values: a flat list "a b c d e f g h i", read as a
        // square matrix row by row. Any other single row stays a row: "1 0 -1" is a 1 x 3 kernel.
        if (rows.Count == 1 && rows[0].Length > 1)
        {
            int size = (int)Math.Round(Math.Sqrt(rows[0].Length));
            if (size * size == rows[0].Length)
            {
                rows = rows[0].Chunk(size).ToList(); // Chunk(3): [a b c] [d e f] [g h i]
            }
        }

        int columns = rows[0].Length;
        if (rows.Any(row => row.Length != columns))
        {
            throw new FormatException($"{name}: all rows must have the same number of values.");
        }
        if (rows.Count % 2 == 0 || columns % 2 == 0)
        {
            throw new FormatException(
                $"{name} is {rows.Count} x {columns}: both sizes must be odd (3, 5, 7...), so that it has a centre.");
        }

        var matrix = new double[rows.Count, columns];
        for (int r = 0; r < rows.Count; r++)
        {
            for (int c = 0; c < columns; c++)
            {
                // InvariantCulture: "0.5" and "-1" must parse the same way on every system language.
                if (!double.TryParse(rows[r][c], NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ||
                    !double.IsFinite(value))
                {
                    throw new FormatException($"{name}: '{rows[r][c]}' is not a number.");
                }
                matrix[r, c] = value;
            }
        }
        return matrix;
    }
}
