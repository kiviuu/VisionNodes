using System.Globalization;
using System.Text;
using VisionNodes.Core.Evaluation;

namespace VisionNodes.Core.Batch;

/// <summary>Result of one item, as sent by a worker to the single consumer.</summary>
/// <param name="Error">Null when the image was processed and saved.</param>
/// <param name="Measurements">One value per <see cref="BatchPlan.Columns"/> entry; null = no value.</param>
/// <param name="Tables">One table per <see cref="BatchPlan.Tables"/> entry; null = not produced.</param>
internal sealed record BatchItemResult(BatchItem Item, string? Error, double?[] Measurements, MeasurementTable?[] Tables)
{
    /// <summary>What the item added to the training data set - itself and its augmented copies (null: no Dataset node, or the item failed).</summary>
    public IReadOnlyList<DatasetEntry>? Dataset { get; init; }

    /// <summary>
    /// A video result: the item's frame, already 8-bit BGR, for the consumer to append in order. Owned by the result
    /// until the video writer took it (then disposed there); null when the run writes no video or the item failed.
    /// </summary>
    public OpenCvSharp.Mat? VideoFrame { get; init; }
}

/// <summary>
/// A CSV file whose rows are grouped by item (image) and written IN THE ORDER OF THE ITEMS, although the
/// workers finish in any order. Used for measurements.csv (one row per image) and objects.csv (one row
/// per object, so 0..N rows per image).
/// </summary>
/// <remarks>
/// <para>
/// Format: RFC 4180 - comma-separated, a dot as the decimal separator (InvariantCulture), fields with
/// commas or quotes in "...". That is what Python/pandas, R or another program expect. A Polish Excel
/// expects ';' and decimal commas: open the file with Data -> From text/CSV instead of a double-click.
/// UTF-8 WITH a BOM (3 marker bytes at the start), so that Excel recognises Polish letters in file names.
/// </para>
/// <para>
/// Order: a REORDER BUFFER. Items arrive as workers finish (2, 0, 1, 4, 3...). The rows of an item are
/// written only when all items before it are written; items that come too early wait in a sorted
/// dictionary. Rows are still written while the batch runs (and flushed), so a crash or cancellation
/// keeps what was done.
/// </para>
/// <para>Not thread-safe on purpose: exactly one consumer uses it (see BatchRunner).</para>
/// </remarks>
internal sealed class OrderedCsv : IAsyncDisposable
{
    private readonly StreamWriter _writer;
    private readonly SortedDictionary<int, IReadOnlyList<IReadOnlyList<string>>> _waiting = new();
    private int _nextIndex; // the item that must be written next

    private OrderedCsv(StreamWriter writer) => _writer = writer;

    /// <summary>Creates (overwrites) the file and writes the header.</summary>
    /// <exception cref="IOException">E.g. the file is open in Excel, which locks it.</exception>
    public static OrderedCsv Create(string path, IEnumerable<string> header)
    {
        var writer = new StreamWriter(path, append: false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        writer.WriteLine(Row(header));
        writer.Flush();
        return new OrderedCsv(writer);
    }

    /// <summary>The rows of item <paramref name="index"/> (may be none, e.g. a failed image in objects.csv).</summary>
    public async Task AddAsync(int index, IReadOnlyList<IReadOnlyList<string>> rows)
    {
        _waiting.Add(index, rows);
        bool wrote = false;
        while (_waiting.Remove(_nextIndex, out IReadOnlyList<IReadOnlyList<string>>? next))
        {
            await WriteAsync(next).ConfigureAwait(false);
            _nextIndex++;
            wrote = true;
        }
        if (wrote)
        {
            await _writer.FlushAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Writes rows still waiting for an earlier item (only after a cancellation: some items never finished),
    /// still sorted, then closes the file.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        foreach (IReadOnlyList<IReadOnlyList<string>> rows in _waiting.Values)
        {
            await WriteAsync(rows).ConfigureAwait(false);
        }
        _waiting.Clear();
        await _writer.DisposeAsync().ConfigureAwait(false);
    }

    private async Task WriteAsync(IReadOnlyList<IReadOnlyList<string>> rows)
    {
        foreach (IReadOnlyList<string> row in rows)
        {
            await _writer.WriteLineAsync(Row(row)).ConfigureAwait(false);
        }
    }

    /// <summary>A number as text: invariant culture ("0.5"), and an empty field for "no value" (null, NaN).</summary>
    public static string Number(double? value) =>
        value is { } v && double.IsFinite(v) ? v.ToString(CultureInfo.InvariantCulture) : "";

    /// <summary>
    /// A TEXT field (file name, error, column name) that a spreadsheet must show as text: one starting with = + - @
    /// (or a tab / carriage return) gets an apostrophe in front. Excel and LibreOffice run such a cell as a formula -
    /// "=HYPERLINK(...)" in a file name, or in an error message the user's Python code chose, would become a live
    /// formula in the user's spreadsheet ("CSV injection"). Numbers do not go through here: "-1.5" stays a number.
    /// </summary>
    public static string Text(string value) =>
        value.Length > 0 && value[0] is '=' or '+' or '-' or '@' or '\t' or '\r' ? "'" + value : value;

    private static string Row(IEnumerable<string> fields) => string.Join(",", fields.Select(Escape));

    /// <summary>RFC 4180: a field with a comma, quote or line break is quoted, and quotes inside are doubled.</summary>
    private static string Escape(string field) =>
        field.AsSpan().IndexOfAny(",\"\r\n") >= 0 ? $"\"{field.Replace("\"", "\"\"")}\"" : field;
}
