using System;
using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VisionNodes.Core.Evaluation;

namespace VisionNodes.App.ViewModels.Editor;

/// <summary>One row of the table preview: the raw values (for sorting) and the texts shown in the cells.</summary>
public sealed class TableRowViewModel(IReadOnlyList<double> values)
{
    public IReadOnlyList<double> Values { get; } = values;

    /// <summary>Formatted once, not on every redraw. Bound by index: "Cells[3]".</summary>
    public IReadOnlyList<string> Cells { get; } = values.Select(Format).ToArray();

    /// <summary>
    /// Whole numbers as they are ("123"), others with up to 3 decimals, tiny ones in scientific notation
    /// (Hu moments are often around 1E-06 and would otherwise all show as "0"); "-" = no value (NaN).
    /// </summary>
    private static string Format(double value) => value switch
    {
        double.NaN => "-",
        _ when value == Math.Floor(value) && Math.Abs(value) < 1e15 => value.ToString("0"),
        _ when Math.Abs(value) < 0.001 => value.ToString("0.###E+0"),
        _ => value.ToString("0.###")
    };
}

/// <summary>
/// A MeasurementTable shown in the preview area (the view builds one column per <see cref="Columns"/> entry).
/// Clicking a column header sorts by it; clicking again reverses the order.
/// </summary>
/// <remarks>
/// TableView (Avalonia 12) is read-only and has no sorting of its own - and does not need one: sorting
/// is just a new order of the rows, so the ViewModel replaces <see cref="Rows"/> and the view follows.
/// </remarks>
public sealed partial class TablePreviewViewModel : ViewModelBase
{
    private readonly IReadOnlyList<TableRowViewModel> _original;

    public TablePreviewViewModel(MeasurementTable table)
    {
        Source = table;
        Columns = table.Columns;
        _original = table.Rows.Select(row => new TableRowViewModel(row)).ToList();
        Rows = _original;
    }

    public IReadOnlyList<string> Columns { get; }

    [ObservableProperty]
    public partial IReadOnlyList<TableRowViewModel> Rows { get; set; }

    /// <summary>The column the rows are sorted by (-1 = original order) and in which direction.</summary>
    [ObservableProperty]
    public partial int SortColumn { get; set; } = -1;

    [ObservableProperty]
    public partial bool SortDescending { get; set; }

    public string Summary => $"{_original.Count} object(s) · click a column header to sort";

    /// <summary>Header text with an arrow on the sorted column, e.g. "Area v".</summary>
    public string HeaderOf(int column) =>
        column == SortColumn ? $"{Columns[column]} {(SortDescending ? "▼" : "▲")}" : Columns[column];

    /// <summary>
    /// The view for a NEW table after a re-evaluation: keeps the sorting of the previous one when the
    /// columns are the same, so moving a slider does not throw the user back to the original order.
    /// </summary>
    public static TablePreviewViewModel? Update(TablePreviewViewModel? previous, MeasurementTable? table)
    {
        if (table is null)
        {
            return null;
        }
        if (previous?.Source == table)
        {
            return previous; // the node was not recomputed: literally the same (immutable) table
        }
        var next = new TablePreviewViewModel(table);
        if (previous is { SortColumn: >= 0 } && previous.Columns.SequenceEqual(table.Columns))
        {
            next.Sort(previous.SortColumn, previous.SortDescending);
        }
        return next;
    }

    private MeasurementTable? Source { get; init; }

    [RelayCommand]
    private void SortBy(int column) =>
        Sort(column, descending: column == SortColumn && !SortDescending); // same column again: reverse

    private void Sort(int column, bool descending)
    {
        SortDescending = descending;
        SortColumn = column;

        // NaN ("-") always goes to the end, in both directions: missing values are not "the smallest".
        IEnumerable<TableRowViewModel> withValue = _original.Where(r => !double.IsNaN(r.Values[column]));
        IEnumerable<TableRowViewModel> sorted = SortDescending
            ? withValue.OrderByDescending(r => r.Values[column])
            : withValue.OrderBy(r => r.Values[column]);
        Rows = sorted.Concat(_original.Where(r => double.IsNaN(r.Values[column]))).ToList();
    }
}
