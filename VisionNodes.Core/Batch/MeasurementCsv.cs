using System.Globalization;
using System.Text;

namespace VisionNodes.Core.Batch;

/// <summary>Result of one item, as sent by a worker to the single consumer.</summary>
/// <param name="Error">Null when the image was processed and saved.</param>
/// <param name="Measurements">One value per <see cref="BatchPlan.Columns"/> entry; null = no value.</param>
internal sealed record BatchItemResult(BatchItem Item, string? Error, double?[] Measurements);

/// <summary>
/// measurements.csv: one row per image, IN THE ORDER OF THE FILES, although the workers finish in any order.
/// </summary>
/// <remarks>
/// <para>
/// Format: RFC 4180 - comma-separated, a dot as the decimal separator (InvariantCulture), fields with
/// commas or quotes in "...". That is what Python/pandas, R or another program expect. A Polish Excel
/// expects ';' and decimal commas: open the file with Data -> From text/CSV instead of a double-click.
/// UTF-8 WITH a BOM (3 marker bytes at the start), so that Excel recognises Polish letters in file names.
/// </para>
/// <para>
/// Order: a REORDER BUFFER. Results arrive as workers finish (2, 0, 1, 4, 3...). A row is written only when
/// all rows before it are written; results that come too early wait in a sorted dictionary. Rows are
/// still written while the batch runs (and flushed), so a crash or cancellation keeps what was done.
/// </para>
/// <para>Not thread-safe on purpose: exactly one consumer uses it (see BatchRunner).</para>
/// </remarks>
internal sealed class MeasurementCsv : IAsyncDisposable
{
    private readonly StreamWriter _writer;
    private readonly SortedDictionary<int, BatchItemResult> _waiting = new();
    private int _nextIndex; // the row that must be written next

    private MeasurementCsv(StreamWriter writer) => _writer = writer;

    /// <summary>Creates (overwrites) the file and writes the header.</summary>
    /// <exception cref="IOException">E.g. the file is open in Excel, which locks it.</exception>
    public static MeasurementCsv Create(string path, IReadOnlyList<MeasurementColumn> columns)
    {
        var writer = new StreamWriter(path, append: false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        writer.WriteLine(Row(["file", "status", "error", .. columns.Select(c => c.Header)]));
        writer.Flush();
        return new MeasurementCsv(writer);
    }

    public async Task AddAsync(BatchItemResult result)
    {
        _waiting.Add(result.Item.Index, result);
        bool wrote = false;
        while (_waiting.Remove(_nextIndex, out BatchItemResult? next))
        {
            await _writer.WriteLineAsync(Format(next)).ConfigureAwait(false);
            _nextIndex++;
            wrote = true;
        }
        if (wrote)
        {
            await _writer.FlushAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Writes rows still waiting for an earlier one (only after a cancellation: some items never finished),
    /// still sorted, then closes the file.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        foreach (BatchItemResult result in _waiting.Values)
        {
            await _writer.WriteLineAsync(Format(result)).ConfigureAwait(false);
        }
        _waiting.Clear();
        await _writer.DisposeAsync().ConfigureAwait(false);
    }

    private static string Format(BatchItemResult result) =>
        Row([
            Path.GetFileName(result.Item.SourcePath),
            result.Error is null ? "ok" : "failed",
            result.Error ?? "",
            .. result.Measurements.Select(v => v?.ToString(CultureInfo.InvariantCulture) ?? "")
        ]);

    private static string Row(IEnumerable<string> fields) => string.Join(",", fields.Select(Escape));

    /// <summary>RFC 4180: a field with a comma, quote or line break is quoted, and quotes inside are doubled.</summary>
    private static string Escape(string field) =>
        field.AsSpan().IndexOfAny(",\"\r\n") >= 0 ? $"\"{field.Replace("\"", "\"\"")}\"" : field;
}
