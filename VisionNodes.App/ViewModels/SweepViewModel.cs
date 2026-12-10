using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VisionNodes.App.Services;
using VisionNodes.Core.Batch;
using VisionNodes.Core.Model;
using VisionNodes.Core.Registry;

namespace VisionNodes.App.ViewModels;

/// <summary>A sweep setting written back into the graph: which node, which parameter, which value.</summary>
public sealed record SweepSetting(Guid NodeId, ParameterDescriptor Parameter, object Value);

/// <summary>An entry of the parameter list: a parameter, or "(none)" for the optional second axis.</summary>
public sealed record SweepParameterOption(string Label, SweepParameter? Parameter);

/// <summary>One varied parameter: the choice and the values typed for it.</summary>
public sealed partial class SweepAxisViewModel : ObservableObject
{
    private readonly GraphSnapshot _snapshot;
    private readonly Action _changed;

    public SweepAxisViewModel(string header, IReadOnlyList<SweepParameterOption> options, GraphSnapshot snapshot, Action changed)
    {
        Header = header;
        Options = options;
        _snapshot = snapshot;
        _changed = changed;
    }

    public string Header { get; }

    public IReadOnlyList<SweepParameterOption> Options { get; }

    [ObservableProperty]
    public partial SweepParameterOption? Selected { get; set; }

    /// <summary>"0.3; 0.4; 0.5", "Mean; Gaussian", "false; true".</summary>
    [ObservableProperty]
    public partial string ValuesText { get; set; } = "";

    /// <summary>Why the values cannot be used; empty when they can.</summary>
    [ObservableProperty]
    public partial string Error { get; set; } = "";

    public bool HasParameter => Selected?.Parameter is not null;

    /// <summary>The axis as the plan takes it; null when no parameter is chosen or the values are wrong.</summary>
    public SweepAxis? Axis { get; private set; }

    partial void OnSelectedChanged(SweepParameterOption? value)
    {
        // A first suggestion around the parameter's current value - the user edits it from there.
        if (value?.Parameter is { } parameter)
        {
            Node? node = _snapshot.Nodes.FirstOrDefault(n => n.Id == parameter.NodeId);
            ValuesText = SweepValues.Suggest(parameter.Parameter, node is null ? null : parameter.Parameter.GetValue(node));
        }
        OnPropertyChanged(nameof(HasParameter));
        Update();
    }

    partial void OnValuesTextChanged(string value) => Update();

    private void Update()
    {
        Axis = null;
        Error = "";
        if (Selected?.Parameter is { } parameter)
        {
            IReadOnlyList<object>? values = SweepValues.TryParse(parameter.Parameter, ValuesText, out string? error);
            Error = error ?? "";
            Axis = values is null ? null : new SweepAxis(parameter, values);
        }
        _changed();
    }
}

/// <summary>One setting in the result table: the values (for Apply), the texts shown, the numbers to sort by.</summary>
public sealed class SweepRowViewModel(SweepRow row, IReadOnlyList<string> cells, IReadOnlyList<double> sortKeys)
{
    public SweepRow Row { get; } = row;

    /// <summary>Bound by index: "Cells[3]".</summary>
    public IReadOnlyList<string> Cells { get; } = cells;

    public IReadOnlyList<double> SortKeys { get; } = sortKeys;
}

/// <summary>
/// The parameter sweep window: choose one or two parameters and their values, run every combination on every image,
/// compare the means of the graph's numbers - and Apply the best setting to the graph.
/// </summary>
public sealed partial class SweepViewModel : ViewModelBase
{
    private readonly GraphSnapshot _snapshot;
    private readonly IFileDialogService _dialogs;
    private readonly Action<IReadOnlyList<SweepSetting>> _apply;
    private SweepPlan? _plan;
    private SweepPlan? _ranPlan;
    private SweepResult? _result;
    private IReadOnlyList<SweepRowViewModel> _originalRows = [];

    /// <param name="apply">Writes a setting into the live graph (one undo step).</param>
    /// <param name="maxCombinations">More combinations are refused (Tools > Settings).</param>
    public SweepViewModel(GraphSnapshot snapshot, NodeRegistry registry, IFileDialogService dialogs,
        Action<IReadOnlyList<SweepSetting>> apply, int maxCombinations = SweepPlan.DefaultMaxCombinations)
    {
        _maxCombinations = maxCombinations; // first: the constructor already plans
        _snapshot = snapshot;
        _dialogs = dialogs;
        _apply = apply;
        List<SweepParameterOption> parameters = SweepPlan.Parameters(snapshot, registry)
            .Select(p => new SweepParameterOption(p.Label, p)).ToList();
        HasParameters = parameters.Count > 0;
        First = new SweepAxisViewModel("Vary", parameters, snapshot, UpdatePlan);
        Second = new SweepAxisViewModel("and", [new SweepParameterOption("(nothing else)", null), .. parameters], snapshot, UpdatePlan);
        // A first parameter is chosen at once (with suggested values): the window opens ready to run.
        First.Selected = parameters.FirstOrDefault();
        Second.Selected = Second.Options[0];
    }

    public SweepAxisViewModel First { get; }

    public SweepAxisViewModel Second { get; }

    public bool HasParameters { get; }

    /// <summary>"12 settings x 20 images = 240 evaluations", or what is missing.</summary>
    [ObservableProperty]
    public partial string PlanText { get; set; } = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RunCommand))]
    public partial bool CanStart { get; set; }

    private readonly int _maxCombinations;

    public int MaxParallelism { get; } = Environment.ProcessorCount;

    [ObservableProperty]
    public partial int Parallelism { get; set; } = BatchOptions.DefaultParallelism;

    [ObservableProperty]
    public partial int Total { get; set; } = 1;

    [ObservableProperty]
    public partial int Completed { get; set; }

    [ObservableProperty]
    public partial string ProgressText { get; set; } = "";

    [ObservableProperty]
    public partial string ResultText { get; set; } = "";

    /// <summary>
    /// The result table's column headers, shortened (see <see cref="ShortHeaders"/>); the view builds the columns
    /// when this changes. The full names are in <see cref="ColumnTips"/>.
    /// </summary>
    [ObservableProperty]
    public partial IReadOnlyList<string> Columns { get; set; } = [];

    /// <summary>The full column names ("Evaluate segmentation / F1") - the headers' tooltips, and what code looks for.</summary>
    public IReadOnlyList<string> ColumnTips { get; private set; } = [];

    /// <summary>
    /// "Evaluate segmentation / F1" -> "F1": the node's name makes the table wide and hard to read. Only where the
    /// short name is unique - two nodes giving an "Area" keep their full names, or the columns could not be told apart.
    /// </summary>
    internal static IReadOnlyList<string> ShortHeaders(IReadOnlyList<string> full)
    {
        string[] shorts = full.Select(name => name.LastIndexOf(" / ", StringComparison.Ordinal) is var at and >= 0
            ? name[(at + 3)..] : name).ToArray();
        return shorts.Select((name, i) => shorts.Count(s => s == name) == 1 ? name : full[i]).ToList();
    }

    [ObservableProperty]
    public partial IReadOnlyList<SweepRowViewModel> Rows { get; set; } = [];

    [ObservableProperty]
    public partial int SortColumn { get; set; } = -1;

    [ObservableProperty]
    public partial bool SortDescending { get; set; }

    public bool HasResult => Rows.Count > 0;

    partial void OnRowsChanged(IReadOnlyList<SweepRowViewModel> value) => OnPropertyChanged(nameof(HasResult));

    public string HeaderOf(int column) =>
        column == SortColumn ? $"{Columns[column]} {(SortDescending ? "▼" : "▲")}" : Columns[column];

    private void UpdatePlan()
    {
        if (First is null || Second is null)
        {
            return; // called while the axes are being created
        }
        _plan = null;
        if (!HasParameters)
        {
            PlanText = "The graph has no parameters to vary (numbers, switches or choices of its nodes).";
        }
        else if (First.Error.Length > 0 || Second.Error.Length > 0 || First.Axis is null)
        {
            PlanText = "Correct the values first.";
        }
        else
        {
            List<SweepAxis> axes = Second.Axis is { } second ? [First.Axis, second] : [First.Axis];
            _plan = SweepPlan.TryCreate(_snapshot, axes, out string? problem, _maxCombinations);
            PlanText = _plan is null
                ? problem!
                : $"{_plan.Combinations.Count} setting(s) x {_plan.Items.Count} {(_plan.IsVideo ? "frame(s)" : "image(s)")} = " +
                  $"{_plan.Evaluations} evaluation(s). Compared: the mean of {_plan.Columns.Count} number(s) of the graph.";
        }
        CanStart = _plan is not null;
    }

    [RelayCommand(CanExecute = nameof(CanStart), IncludeCancelCommand = true)]
    private async Task RunAsync(CancellationToken cancellationToken)
    {
        SweepPlan plan = _plan!;
        Completed = 0;
        Total = (int)Math.Min(plan.Evaluations, int.MaxValue);
        ResultText = "";
        ProgressText = "Starting...";
        // Created on the UI thread: Report posts back here (see BatchViewModel).
        var progress = new Progress<SweepProgress>(p =>
        {
            Completed = p.Completed;
            ProgressText = $"{p.Completed} / {p.Total}";
        });

        SweepResult result = await SweepRunner.RunAsync(plan, Parallelism, progress, cancellationToken);
        _ranPlan = plan;
        _result = result;
        ShowResult(plan, result);
        string time = $"{result.Elapsed.TotalSeconds:0.0} s";
        ResultText = (result.Cancelled ? $"Cancelled after {time} - the means use the images finished so far." : $"Done in {time}.")
                     + BestText(plan)
                     + (result.FirstProblem is { } problem ? $" Some settings failed, e.g. {problem}" : "");
        ExportCommand.NotifyCanExecuteChanged();
    }

    /// <summary>" Best F1: 0.87 at Threshold = 120." - when the graph has an F1 (Evaluate segmentation).</summary>
    private string BestText(SweepPlan plan)
    {
        int f1 = ColumnTips.ToList().FindIndex(c => c.EndsWith("/ F1", StringComparison.Ordinal));
        if (f1 < 0 || Rows.Count == 0 || double.IsNaN(Rows[0].SortKeys[f1]))
        {
            return "";
        }
        SweepRowViewModel best = Rows[0]; // sorted by F1, highest first (ShowResult)
        string setting = string.Join(", ", plan.Axes.Select((a, i) => $"{a.Parameter.Label} = {SweepValues.Format(best.Row.Values[i])}"));
        return $" Best F1: {best.Cells[f1]} at {setting}.";
    }

    private void ShowResult(SweepPlan plan, SweepResult result)
    {
        // The tips first: setting Columns makes the view build the headers, which read them.
        ColumnTips = [.. plan.Axes.Select(a => a.Parameter.Label), .. plan.Columns.Select(c => c.Header), "Failed"];
        Columns = ShortHeaders(ColumnTips);
        _originalRows = result.Rows.Select(row =>
        {
            var cells = new List<string>();
            var keys = new List<double>();
            for (int i = 0; i < row.Values.Count; i++)
            {
                cells.Add(SweepValues.Format(row.Values[i]));
                keys.Add(Convert.ToDouble(row.Values[i], CultureInfo.InvariantCulture)); // enum / bool: their number
            }
            foreach (double? mean in row.Means)
            {
                cells.Add(mean is { } m ? FormatNumber(m) : "-");
                keys.Add(mean ?? double.NaN);
            }
            cells.Add(row.Failed.ToString(CultureInfo.InvariantCulture));
            keys.Add(row.Failed);
            return new SweepRowViewModel(row, cells, keys);
        }).ToList();
        Rows = _originalRows;
        SortColumn = -1;
        // With an F1: the best setting on top at once.
        int f1 = ColumnTips.ToList().FindIndex(c => c.EndsWith("/ F1", StringComparison.Ordinal));
        if (f1 >= 0)
        {
            Sort(f1, descending: true);
        }
    }

    private static string FormatNumber(double value) => value switch
    {
        _ when value == Math.Floor(value) && Math.Abs(value) < 1e15 => value.ToString("0", CultureInfo.InvariantCulture),
        _ => value.ToString("0.####", CultureInfo.InvariantCulture)
    };

    [RelayCommand]
    private void SortBy(int column) => Sort(column, descending: column != SortColumn || !SortDescending);

    private void Sort(int column, bool descending)
    {
        SortColumn = column;
        SortDescending = descending;
        // A missing number ("-") goes to the end in both directions.
        IEnumerable<SweepRowViewModel> withValue = _originalRows.Where(r => !double.IsNaN(r.SortKeys[column]));
        IEnumerable<SweepRowViewModel> sorted = descending
            ? withValue.OrderByDescending(r => r.SortKeys[column])
            : withValue.OrderBy(r => r.SortKeys[column]);
        Rows = sorted.Concat(_originalRows.Where(r => double.IsNaN(r.SortKeys[column]))).ToList();
    }

    /// <summary>"Apply": the row's values into the graph's parameters - one undo step (Ctrl+Z takes it back).</summary>
    [RelayCommand]
    private void Apply(SweepRowViewModel row)
    {
        if (_ranPlan is not { } plan)
        {
            return;
        }
        _apply(plan.Axes.Select((axis, i) => new SweepSetting(axis.Parameter.NodeId, axis.Parameter.Parameter, row.Row.Values[i])).ToList());
        ResultText = "Applied: " + string.Join(", ", plan.Axes.Select((a, i) => $"{a.Parameter.Label} = {SweepValues.Format(row.Row.Values[i])}")) +
                     ". Ctrl+Z in the editor undoes it.";
    }

    private bool CanExport() => _result is not null;

    /// <summary>The whole table as CSV (one row per setting), e.g. for a chart in a spreadsheet.</summary>
    [RelayCommand(CanExecute = nameof(CanExport))]
    private async Task ExportAsync()
    {
        string? path = await _dialogs.SaveCsvAsync("sweep.csv");
        if (path is null)
        {
            return;
        }
        try
        {
            await File.WriteAllTextAsync(path, SweepRunner.ToCsv(_ranPlan!, _result!));
            ResultText = $"Saved {path}.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ResultText = $"Cannot save {Path.GetFileName(path)}: {ex.Message}";
        }
    }
}
