namespace VisionNodes.Core.Evaluation;

/// <summary>
/// The value of a <see cref="Model.PortType.Table"/> port: one row per object, one column per measured feature.
/// </summary>
/// <remarks>
/// <para>
/// IMMUTABLE (read-only lists, no setters) - and that is the whole design. A Mat must be copied before it
/// leaves the evaluation (the background thread may dispose it), but an object that can never change can be
/// handed to the UI, to the CSV writer and to the next node as it is: nobody can modify it under anybody
/// else's feet. It also holds no native memory, so it needs no Dispose.
/// </para>
/// <para>A value that does not exist for an object (circularity of a single pixel) is NaN; shown as "-".</para>
/// </remarks>
public sealed class MeasurementTable
{
    public MeasurementTable(IReadOnlyList<string> columns, IReadOnlyList<IReadOnlyList<double>> rows)
    {
        if (rows.Any(row => row.Count != columns.Count))
        {
            throw new ArgumentException("Every row must have one value per column.", nameof(rows));
        }
        Columns = columns;
        Rows = rows;
    }

    public IReadOnlyList<string> Columns { get; }

    public IReadOnlyList<IReadOnlyList<double>> Rows { get; }

    /// <summary>Index of a column by its name, or -1.</summary>
    public int IndexOf(string column)
    {
        for (int i = 0; i < Columns.Count; i++)
        {
            if (string.Equals(Columns[i], column, StringComparison.Ordinal))
            {
                return i;
            }
        }
        return -1;
    }
}
