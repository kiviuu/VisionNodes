using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VisionNodes.App.ViewModels.Editor;
using VisionNodes.Core.Evaluation;

namespace VisionNodes.App.ViewModels;

/// <summary>How the profile names a node: its title, and the groups it lies in ("" = the main graph).</summary>
public readonly record struct NodeLabel(string Name, string Where);

/// <summary>
/// The "Profile" tab next to the preview: where the time of each evaluation goes, on which threads, and how much
/// memory the results take. Updated after EVERY evaluation (EditorViewModel.RefreshAsync) - while a slider is
/// dragged it follows live.
/// </summary>
/// <remarks>
/// Pure presentation of <see cref="EvaluationReport.Timings"/>: Core measures (GraphEvaluator stamps every
/// node with its start, duration and thread), this class only sorts, scales and formats.
/// </remarks>
public sealed partial class ProfileViewModel : ViewModelBase
{
    private const int HistoryLength = 60;

    private readonly Action<Guid> _reveal;
    private readonly Action<int> _setParallelism;
    private readonly Action _recomputeAll;
    private readonly List<double> _history = new();
    private List<ProfileRowViewModel> _all = new(); // the last run's rows, before sorting / filtering

    /// <param name="reveal">Shows a node on the canvas (a click on a row).</param>
    /// <param name="setParallelism">Sets how many nodes may compute at once (the evaluation session).</param>
    /// <param name="recomputeAll">Throws the cached results away and evaluates everything again.</param>
    /// <param name="parallelism">The current setting.</param>
    public ProfileViewModel(Action<Guid> reveal, Action<int> setParallelism, Action recomputeAll, int parallelism)
    {
        _reveal = reveal;
        _setParallelism = setParallelism;
        _recomputeAll = recomputeAll;
        NodesAtOnce = parallelism;
    }

    /// <summary>
    /// How many nodes may compute at the same time; 1 = one after another. decimal? because that is what a
    /// NumericUpDown edits (its Value can also be empty while the user types).
    /// </summary>
    [ObservableProperty]
    public partial decimal? NodesAtOnce { get; set; }

    /// <summary>The upper limit offered: one node per logical processor.</summary>
    public int MaxNodesAtOnce => Environment.ProcessorCount;

    partial void OnNodesAtOnceChanged(decimal? value)
    {
        if (value is { } n)
        {
            _setParallelism((int)Math.Clamp(n, 1, MaxNodesAtOnce));
        }
    }

    /// <summary>Everything again, without the cache: the profile then shows what the whole pipeline costs.</summary>
    [RelayCommand]
    private void RecomputeAll() => _recomputeAll();

    /// <summary>The rows shown, sorted and filtered as the toggles say.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<ProfileRowViewModel> Rows { get; set; } = [];

    [ObservableProperty]
    public partial string Summary { get; set; } = "No evaluation yet.";

    [ObservableProperty]
    public partial string ThreadsText { get; set; } = "";

    [ObservableProperty]
    public partial string MemoryText { get; set; } = "";

    /// <summary>Times of the last evaluations that computed something (ms), oldest first - the chart.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<double> History { get; set; } = [];

    [ObservableProperty]
    public partial string HistoryText { get; set; } = "";

    /// <summary>Slowest nodes on top (default) - or in the order they ran.</summary>
    [ObservableProperty]
    public partial bool SlowestFirst { get; set; } = true;

    /// <summary>Also list the nodes whose cached result was reused (with the time they took when computed).</summary>
    [ObservableProperty]
    public partial bool ShowCached { get; set; } = true;

    /// <summary>Freeze the view to study one run while the editor keeps evaluating.</summary>
    [ObservableProperty]
    public partial bool IsPaused { get; set; }

    partial void OnSlowestFirstChanged(bool value) => ShowRows();

    partial void OnShowCachedChanged(bool value) => ShowRows();

    /// <summary>A new evaluation: rebuild everything from its report.</summary>
    /// <param name="labels">Names of all nodes, groups included (the report knows ids only).</param>
    public void Update(EvaluationReport report, IReadOnlyDictionary<Guid, NodeLabel> labels)
    {
        if (IsPaused)
        {
            return;
        }
        IReadOnlyList<NodeTiming> timings = report.Timings;
        List<NodeTiming> now = timings.Where(t => t.ComputedNow).ToList();

        // The time axis of the timeline: the whole run (at least as long as its last node).
        double runMs = Math.Max(report.Elapsed.TotalMilliseconds,
            now.Count == 0 ? 0 : now.Max(t => (t.Start + t.Duration).TotalMilliseconds));
        double computedMs = now.Sum(t => t.Duration.TotalMilliseconds);

        _all = timings.Select((t, index) => new ProfileRowViewModel(t, index + 1,
                labels.GetValueOrDefault(t.NodeId, new NodeLabel("(unknown node)", "")), runMs, computedMs, RevealCommand))
            .ToList();
        ShowRows();

        Summary = $"Last run: {Ms(report.Elapsed.TotalMilliseconds)} - {report.Stats.Computed} computed, " +
                  $"{report.Stats.Reused} reused from the cache";

        // Threads: with parallel branches several nodes run at once (each on a thread-pool thread); OpenCV may in
        // addition split the work INSIDE a node over its own threads.
        List<int> threads = now.Select(t => t.ThreadId).Distinct().ToList();
        int peak = PeakOverlap(now);
        string limit = report.MaxParallelism == 1 ? "one node at a time" : $"up to {report.MaxParallelism} nodes at once";
        string where = threads.Count switch
        {
            0 => "Nothing was computed (everything came from the cache).",
            1 => $"Nodes ran one after another on background thread #{threads[0]} ({limit}).",
            _ => $"Nodes ran on {threads.Count} background threads, at most {peak} at the same time ({limit})."
        };
        ThreadsText = $"{where} Inside a node, OpenCV uses up to {report.OpenCvThreads} threads.";

        MemoryText = $"Cached results: {Bytes(report.CacheBytes)} - process: {Bytes(Environment.WorkingSet)} " +
                     $"(.NET heap {Bytes(GC.GetTotalMemory(forceFullCollection: false))})";

        // Only runs that computed something: a click that merely changes the selection reuses everything and
        // would fill the chart with zeros.
        if (report.Stats.Computed > 0)
        {
            _history.Add(report.Elapsed.TotalMilliseconds);
            if (_history.Count > HistoryLength)
            {
                _history.RemoveAt(0);
            }
            History = _history.ToList(); // a new list: the chart's binding passes on new objects only
            List<double> sorted = _history.Order().ToList();
            HistoryText = $"Last {_history.Count} changes: fastest {Ms(sorted[0])}, median {Ms(sorted[sorted.Count / 2])}, " +
                          $"slowest {Ms(sorted[^1])}";
        }
    }

    /// <summary>
    /// The most nodes that were computing at the same moment: a sweep over the start / end points of their
    /// intervals in time order (+1 at a start, -1 at an end; ends before starts at the same instant).
    /// </summary>
    private static int PeakOverlap(IEnumerable<NodeTiming> timings)
    {
        int running = 0, peak = 0;
        foreach ((TimeSpan _, int change) in timings
                     .SelectMany(t => new[] { (t.Start, +1), (t.Start + t.Duration, -1) })
                     .OrderBy(e => e.Item1).ThenBy(e => e.Item2))
        {
            running += change;
            peak = Math.Max(peak, running);
        }
        return peak;
    }

    private void ShowRows()
    {
        IEnumerable<ProfileRowViewModel> rows = ShowCached ? _all : _all.Where(r => !r.IsCached);
        Rows = SlowestFirst
            ? rows.OrderBy(r => r.IsCached).ThenByDescending(r => r.Milliseconds).ToList() // computed now first
            : rows.ToList();
    }

    /// <summary>A click on a row: show that node on the canvas (opening its group if needed).</summary>
    [RelayCommand]
    private void Reveal(ProfileRowViewModel? row)
    {
        if (row is not null)
        {
            _reveal(row.NodeId);
        }
    }

    [RelayCommand]
    private void ClearHistory()
    {
        _history.Clear();
        History = [];
        HistoryText = "";
    }

    internal static string Ms(double milliseconds) => NodeViewModel.FormatDuration(TimeSpan.FromMilliseconds(milliseconds));

    internal static string Bytes(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        < 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024):0.#} MB",
        _ => $"{bytes / (1024.0 * 1024 * 1024):0.##} GB"
    };
}

/// <summary>One node in the profile table.</summary>
public sealed class ProfileRowViewModel
{
    public ProfileRowViewModel(NodeTiming timing, int order, NodeLabel label, double runMs, double computedMs, ICommand reveal)
    {
        NodeId = timing.NodeId;
        Order = order;
        Name = label.Name;
        Where = label.Where;
        IsCached = !timing.ComputedNow;
        Milliseconds = timing.Duration.TotalMilliseconds;
        Reveal = reveal;

        StatusText = timing.Status switch
        {
            NodeStatus.Failed => "failed",
            NodeStatus.Skipped => "skipped",
            NodeStatus.Bypassed => "bypassed",
            _ when IsCached => "cached",
            _ => "computed"
        };
        IsFailed = timing.Status == NodeStatus.Failed;
        DurationText = timing.Status is NodeStatus.Skipped or NodeStatus.Bypassed ? "-" : ProfileViewModel.Ms(Milliseconds);
        // Share of the time spent computing in THIS run; a cached node took nothing now.
        Share = IsCached || computedMs <= 0 ? 0 : Milliseconds / computedMs;
        ShareText = IsCached || computedMs <= 0 ? "" : $"{Share:P0}";
        IsSlow = Milliseconds >= 100;
        if (!IsCached && runMs > 0)
        {
            TimelineStart = timing.Start.TotalMilliseconds / runMs;
            TimelineLength = Milliseconds / runMs;
        }
        ThreadText = IsCached || timing.ThreadId == 0 ? "" : $"#{timing.ThreadId}";
        MemoryText = timing.OutputBytes > 0 ? ProfileViewModel.Bytes(timing.OutputBytes) : "";
        ToolTip = $"{Name}{(Where.Length > 0 ? $" (in {Where})" : "")}: {StatusText}, {DurationText}" +
                  (IsCached ? " when it was last computed" : $", step {order} of the run") +
                  (MemoryText.Length > 0 ? $"; its results take {MemoryText}" : "") + ". Click: show it on the canvas.";
    }

    public Guid NodeId { get; }

    /// <summary>Position in the run (1 = first).</summary>
    public int Order { get; }

    public string Name { get; }

    /// <summary>The groups the node lies in, "" for the main graph.</summary>
    public string Where { get; }

    public bool HasWhere => Where.Length > 0;

    public bool IsCached { get; }

    public bool IsFailed { get; }

    public bool IsSlow { get; }

    public double Milliseconds { get; }

    public string StatusText { get; }

    public string DurationText { get; }

    /// <summary>Fraction of this run's computing time (0..1).</summary>
    public double Share { get; }

    public string ShareText { get; }

    public double TimelineStart { get; }

    public double TimelineLength { get; }

    public string ThreadText { get; }

    public string MemoryText { get; }

    public string ToolTip { get; }

    public ICommand Reveal { get; }
}
