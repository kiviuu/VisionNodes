using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Groups;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.IO;
using VisionNodes.Core.Nodes.Scripting;
using VisionNodes.Core.Registry;

namespace VisionNodes.Core.Batch;

/// <summary>A parameter of a node in the graph that a sweep can vary (a number, a switch or a choice).</summary>
/// <param name="Label">"Otsu threshold / Offset" - numbered ("#2") when the graph has two nodes of a kind.</param>
public sealed record SweepParameter(Guid NodeId, ParameterDescriptor Parameter, string Label);

/// <summary>One varied parameter: which, and the values it takes (typed: int, double, bool or the enum).</summary>
public sealed record SweepAxis(SweepParameter Parameter, IReadOnlyList<object> Values);

/// <summary>Progress after each evaluation (one image in one setting).</summary>
public readonly record struct SweepProgress(int Completed, int Total);

/// <summary>One setting of a sweep and what it gave: per Number output the mean over the images.</summary>
/// <param name="Values">One per axis, in axis order.</param>
/// <param name="Means">One per <see cref="SweepPlan.Columns"/> entry; null = no image gave that number.</param>
/// <param name="Failed">Images on which some node failed in this setting.</param>
public sealed record SweepRow(IReadOnlyList<object> Values, IReadOnlyList<double?> Means, int Failed);

/// <param name="FirstProblem">The first error met ("a.png: Watershed: ..."), to say WHY settings failed; null when none.</param>
public sealed record SweepResult(IReadOnlyList<SweepRow> Rows, bool Cancelled, TimeSpan Elapsed, string? FirstProblem);

/// <summary>
/// A parameter sweep, checked before it starts: the images (as a batch run would take them), the varied parameters,
/// every combination of their values, and the Number outputs that are compared.
/// </summary>
/// <remarks>
/// Nothing is written: a sweep only computes. It needs the same source as a batch run (one Image folder or Video),
/// but no Output folder.
/// </remarks>
public sealed class SweepPlan
{
    /// <summary>
    /// More combinations are refused by default: a typo in a range ("0.001" as the step) must not start a week of work.
    /// The app passes its own (Tools > Settings) to <see cref="TryCreate"/>.
    /// </summary>
    public const int DefaultMaxCombinations = 2000;

    private SweepPlan(GraphSnapshot snapshot, Guid sourceNodeId, bool isVideo, IReadOnlyList<BatchItem> items,
        IReadOnlyList<SweepAxis> axes, IReadOnlyList<IReadOnlyList<object>> combinations, IReadOnlyList<MeasurementColumn> columns)
    {
        Snapshot = snapshot;
        SourceNodeId = sourceNodeId;
        IsVideo = isVideo;
        Items = items;
        Axes = axes;
        Combinations = combinations;
        Columns = columns;
    }

    public GraphSnapshot Snapshot { get; }

    public Guid SourceNodeId { get; }

    public bool IsVideo { get; }

    public IReadOnlyList<BatchItem> Items { get; }

    public IReadOnlyList<SweepAxis> Axes { get; }

    /// <summary>Every combination of the axes' values (the last axis changes fastest); one value per axis.</summary>
    public IReadOnlyList<IReadOnlyList<object>> Combinations { get; }

    /// <summary>The Number outputs of the graph, compared between the settings (as measurements.csv names them).</summary>
    public IReadOnlyList<MeasurementColumn> Columns { get; }

    /// <summary>How many evaluations the sweep makes: images x settings.</summary>
    public long Evaluations => (long)Items.Count * Combinations.Count;

    /// <summary>
    /// The parameters a sweep can vary: numbers, switches and choices of the computing nodes - not file paths or texts,
    /// and not the source / output nodes (their settings say what is read and written, not how it is computed).
    /// </summary>
    public static IReadOnlyList<SweepParameter> Parameters(GraphSnapshot snapshot, NodeRegistry registry)
    {
        var parameters = new List<SweepParameter>();
        List<Node> nodes = snapshot.Nodes
            .Where(n => !n.IsBypassed && n is not (ImageFolderNode or VideoNode or LoadImageNode or CameraNode or OutputNode
                or DatasetNode or GroundTruthNode))
            .ToList();
        var seen = new Dictionary<Type, int>();
        foreach (Node node in nodes)
        {
            if (registry.Nodes.FirstOrDefault(d => d.NodeType == node.GetType()) is not { } descriptor)
            {
                continue; // a node the registry does not know (group connection points): nothing to set
            }
            List<ParameterDescriptor> sweepable = descriptor.Parameters.Where(IsSweepable).ToList();
            if (sweepable.Count == 0)
            {
                continue;
            }
            int number = seen[node.GetType()] = seen.GetValueOrDefault(node.GetType()) + 1;
            string name = node is PythonNode { Title.Length: > 0 } python ? python.Title : descriptor.DisplayName;
            bool repeated = nodes.Count(n => n.GetType() == node.GetType()) > 1;
            string label = repeated ? $"{name} #{number}" : name;
            parameters.AddRange(sweepable.Select(p => new SweepParameter(node.Id, p, $"{label} / {p.DisplayName}")));
        }
        return parameters;
    }

    private static bool IsSweepable(ParameterDescriptor parameter) =>
        parameter.AffectsResult && parameter.Kind == ParamKind.Default
        && (parameter.ValueType == typeof(int) || parameter.ValueType == typeof(double) || parameter.ValueType == typeof(bool)
            || parameter.ValueType.IsEnum);

    /// <summary>Checks the graph and the axes; a problem is a message for the user (null plan), not an exception.</summary>
    public static SweepPlan? TryCreate(GraphSnapshot snapshot, IReadOnlyList<SweepAxis> axes, out string? error,
        int maxCombinations = DefaultMaxCombinations)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(axes);
        if (axes.Count == 0)
        {
            error = "Choose a parameter to vary.";
            return null;
        }
        if (axes.GroupBy(a => (a.Parameter.NodeId, a.Parameter.Parameter.Name)).Any(g => g.Count() > 1))
        {
            error = "The same parameter is chosen twice.";
            return null;
        }
        if (axes.FirstOrDefault(a => a.Values.Count == 0) is { } empty)
        {
            error = $"{empty.Parameter.Label}: no values.";
            return null;
        }
        if (axes.FirstOrDefault(a => snapshot.Nodes.All(n => n.Id != a.Parameter.NodeId)) is { } gone)
        {
            error = $"{gone.Parameter.Label}: the node is no longer in the graph.";
            return null;
        }
        long combinations = axes.Aggregate(1L, (product, axis) => product * axis.Values.Count);
        if (combinations > maxCombinations)
        {
            error = $"{combinations} combinations - at most {maxCombinations} (Tools > Settings). Use fewer values (a larger step).";
            return null;
        }

        error = BatchPlan.PlanSource(snapshot, out Node source, out List<(string Path, int? Frame)> sources, out _);
        if (error is not null)
        {
            return null;
        }
        List<BatchItem> items = sources.Select((s, i) => new BatchItem(i, s.Path, s.Path) { Frame = s.Frame }).ToList();
        IReadOnlyList<MeasurementColumn> columns = BatchPlan.MeasurementColumns(snapshot);
        if (columns.Count == 0)
        {
            error = "The graph has no numbers to compare. Add e.g. Evaluate segmentation (with a Ground truth) or Measure objects.";
            return null;
        }
        return new SweepPlan(snapshot, source.Id, source is VideoNode, items, axes, Combine(axes), columns);
    }

    /// <summary>The cartesian product, the last axis changing fastest (a grid read row by row).</summary>
    private static List<IReadOnlyList<object>> Combine(IReadOnlyList<SweepAxis> axes)
    {
        IEnumerable<IReadOnlyList<object>> combinations = [[]];
        foreach (SweepAxis axis in axes)
        {
            combinations = combinations.SelectMany(prefix => axis.Values.Select(value => (IReadOnlyList<object>)[.. prefix, value]));
        }
        return combinations.ToList();
    }
}

/// <summary>Turning what the user typed into the values of a sweep axis, and back.</summary>
public static class SweepValues
{
    /// <summary>
    /// "0.3; 0.4; 0.5" (also commas or spaces between numbers), "Otsu; Triangle" for a choice, "false; true" for a switch.
    /// Numbers outside the parameter's Min / Max are refused, like the parameter panel would.
    /// </summary>
    public static IReadOnlyList<object>? TryParse(ParameterDescriptor parameter, string text, out string? error)
    {
        error = null;
        string[] parts = text.Split([';', ',', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            error = "Enter at least one value.";
            return null;
        }
        var values = new List<object>();
        foreach (string part in parts)
        {
            object? value = ParseOne(parameter, part);
            if (value is null)
            {
                error = parameter.ValueType.IsEnum
                    ? $"'{part}' is not one of: {string.Join(", ", Enum.GetNames(parameter.ValueType))}."
                    : $"'{part}' is not a {(parameter.ValueType == typeof(bool) ? "true / false" : parameter.ValueType == typeof(int) ? "whole number" : "number")}.";
                return null;
            }
            if (value is int or double && Convert.ToDouble(value, CultureInfo.InvariantCulture) is var number
                && (number < parameter.Min || number > parameter.Max))
            {
                error = $"{part} is outside {Format(parameter.Min)} .. {Format(parameter.Max)}.";
                return null;
            }
            if (!values.Contains(value))
            {
                values.Add(value);
            }
        }
        return values;
    }

    private static object? ParseOne(ParameterDescriptor parameter, string text)
    {
        Type type = parameter.ValueType;
        if (type.IsEnum)
        {
            return Enum.TryParse(type, text, ignoreCase: true, out object? choice) && Enum.IsDefined(type, choice!) ? choice : null;
        }
        if (type == typeof(bool))
        {
            return bool.TryParse(text, out bool flag) ? flag : null;
        }
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) || !double.IsFinite(number))
        {
            return null;
        }
        return type == typeof(int)
            ? number == Math.Floor(number) && number is >= int.MinValue and <= int.MaxValue ? (int)number : null
            : number;
    }

    /// <summary>
    /// A first suggestion for the values: every choice of a choice, both states of a switch, and for a number five
    /// values around the current one inside Min / Max (on the parameter's Step when it has one).
    /// </summary>
    public static string Suggest(ParameterDescriptor parameter, object? current)
    {
        Type type = parameter.ValueType;
        if (type.IsEnum)
        {
            return string.Join("; ", Enum.GetNames(type));
        }
        if (type == typeof(bool))
        {
            return "false; true";
        }
        double value = Convert.ToDouble(current ?? 0, CultureInfo.InvariantCulture);
        double step = parameter.Step > 0 ? parameter.Step
            : type == typeof(int) ? Math.Max(1, Math.Round(Math.Abs(value) * 0.25))
            : value != 0 ? Math.Abs(value) * 0.25 : 0.1;
        var values = new List<double>();
        for (int i = -2; i <= 2; i++)
        {
            double v = value + i * step;
            if (v >= parameter.Min && v <= parameter.Max)
            {
                values.Add(type == typeof(int) ? Math.Round(v) : Math.Round(v, 6));
            }
        }
        return string.Join("; ", values.Distinct().Select(v => Format(v)));
    }

    /// <summary>A value as the table and the CSV show it (numbers with a dot, choices by name).</summary>
    public static string Format(object value) => value switch
    {
        double d => d.ToString("0.######", CultureInfo.InvariantCulture),
        int i => i.ToString(CultureInfo.InvariantCulture),
        bool b => b ? "true" : "false",
        _ => value.ToString() ?? ""
    };
}

/// <summary>
/// Runs a <see cref="SweepPlan"/>: every image in every setting, the numbers averaged per setting.
/// </summary>
/// <remarks>
/// <para>
/// The work is split into units of (one image, a run of settings). A unit evaluates its settings one after another
/// with ONE cache: only the changed node and what depends on it is recomputed per setting - reading the image, the
/// grayscale, the ground truth... are computed once per image, not once per setting. That is the whole speed of a
/// sweep: 50 settings of a threshold cost little more than the threshold itself 50 times.
/// </para>
/// <para>
/// Units run in parallel like a batch run's images. With fewer images than workers, each image's settings are split
/// into several units, so a sweep over ONE image still uses all workers.
/// </para>
/// <para>
/// A video is read frame by frame with seeking (as the editor's preview does): a sweep uses few frames, and seeking
/// keeps every unit independent.
/// </para>
/// </remarks>
public static class SweepRunner
{
    public static async Task<SweepResult> RunAsync(SweepPlan plan, int maxParallelism = 0, IProgress<SweepProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        int parallelism = maxParallelism > 0 ? maxParallelism : BatchOptions.DefaultParallelism;
        var stopwatch = Stopwatch.StartNew();
        int combinations = plan.Combinations.Count;
        int columns = plan.Columns.Count;

        // Per setting and column: the sum and the count of the values (merged from the units under a lock).
        var sums = new double[combinations, columns];
        var counts = new int[combinations, columns];
        var failed = new int[combinations];
        var gate = new object();
        string? firstProblem = null;

        int chunks = Math.Clamp((parallelism + plan.Items.Count - 1) / plan.Items.Count, 1, combinations);
        int chunkSize = (combinations + chunks - 1) / chunks;
        var units = plan.Items
            .SelectMany(item => Enumerable.Range(0, chunks)
                .Select(c => (Item: item, First: c * chunkSize, End: Math.Min(combinations, (c + 1) * chunkSize))))
            .Where(u => u.First < u.End)
            .ToList();

        var caches = new ConcurrentBag<EvaluationCache>();
        int completed = 0;
        int total = (int)Math.Min(plan.Evaluations, int.MaxValue);
        bool cancelled = false;
        try
        {
            var options = new ParallelOptions { MaxDegreeOfParallelism = parallelism, CancellationToken = cancellationToken };
            await Parallel.ForEachAsync(units, options, (unit, token) =>
            {
                EvaluationCache cache = caches.TryTake(out EvaluationCache? pooled) ? pooled : new EvaluationCache();
                try
                {
                    GraphSnapshot image = ForItem(plan, unit.Item);
                    var copies = new Dictionary<(int Axis, object Value), Node>();
                    for (int c = unit.First; c < unit.End; c++)
                    {
                        token.ThrowIfCancellationRequested();
                        GraphSnapshot setting = WithValues(image, plan.Axes, plan.Combinations[c], copies);
                        GraphEvaluator.Evaluate(setting, cache, token);
                        string? problem = FirstFailure(setting, cache);
                        lock (gate)
                        {
                            for (int i = 0; i < columns; i++)
                            {
                                OutputRef output = plan.Columns[i].Output;
                                if (cache.GetNumber(output.NodeId, output.PortId) is { } value)
                                {
                                    sums[c, i] += value;
                                    counts[c, i]++;
                                }
                            }
                            if (problem is not null)
                            {
                                failed[c]++;
                                firstProblem ??= $"{unit.Item.Label}: {problem}";
                            }
                        }
                        progress?.Report(new SweepProgress(Interlocked.Increment(ref completed), total));
                    }
                }
                finally
                {
                    caches.Add(cache);
                }
                return ValueTask.CompletedTask;
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            cancelled = true;
        }
        finally
        {
            foreach (EvaluationCache cache in caches)
            {
                cache.Dispose();
            }
        }

        var rows = new List<SweepRow>(combinations);
        for (int c = 0; c < combinations; c++)
        {
            var means = new double?[columns];
            for (int i = 0; i < columns; i++)
            {
                means[i] = counts[c, i] > 0 ? sums[c, i] / counts[c, i] : null;
            }
            rows.Add(new SweepRow(plan.Combinations[c], means, failed[c]));
        }
        return new SweepResult(rows, cancelled, stopwatch.Elapsed, firstProblem);
    }

    /// <summary>The graph on one image: the source gives it, the Ground truth nodes read its file.</summary>
    private static GraphSnapshot ForItem(SweepPlan plan, BatchItem item)
    {
        GraphSnapshot snapshot = item.Frame is { } frame
            ? plan.Snapshot.WithChangedNode<VideoNode>(plan.SourceNodeId, source => source.PreviewFrame = frame)
            : plan.Snapshot.WithChangedNode<ImageFolderNode>(plan.SourceNodeId, source => source.BatchFile = item.SourcePath);
        return GroundTruthNode.Bind(snapshot, SourceItem.Of(item));
    }

    /// <summary>
    /// One setting: each varied node replaced by a copy with its value. A changed copy has a new Version, so the cache
    /// recomputes it and what depends on it - and reuses everything before it.
    /// </summary>
    /// <remarks>
    /// One copy per (axis, value), kept for the whole unit: with two axes the outer one keeps its value for a whole row
    /// of settings, and passing the SAME copy again keeps its Version - its node is not recomputed for every setting of
    /// the inner axis. (Two parameters of ONE node on both axes: the node is copied once per setting, as it must be.)
    /// </remarks>
    private static GraphSnapshot WithValues(GraphSnapshot snapshot, IReadOnlyList<SweepAxis> axes, IReadOnlyList<object> values,
        Dictionary<(int Axis, object Value), Node> copies)
    {
        var replacements = new Dictionary<Guid, Node>();
        for (int i = 0; i < axes.Count; i++)
        {
            SweepParameter parameter = axes[i].Parameter;
            if (replacements.TryGetValue(parameter.NodeId, out Node? shared))
            {
                // Another axis already changed this node in this setting: change a fresh copy of that one.
                Node both = shared.CreateSnapshot();
                parameter.Parameter.SetValue(both, values[i]);
                replacements[parameter.NodeId] = both;
                continue;
            }
            if (!copies.TryGetValue((i, values[i]), out Node? copy))
            {
                copy = snapshot.Nodes.First(n => n.Id == parameter.NodeId).CreateSnapshot();
                parameter.Parameter.SetValue(copy, values[i]);
                copies[(i, values[i])] = copy;
            }
            replacements[parameter.NodeId] = copy;
        }
        return snapshot.WithNodes(replacements);
    }

    private static string? FirstFailure(GraphSnapshot snapshot, EvaluationCache cache) =>
        snapshot.Nodes
            .Where(node => cache.GetOutcome(node.Id)?.Status == NodeStatus.Failed)
            .Select(node => $"{BatchPlan.DisplayNameOf(node)}: {cache.GetOutcome(node.Id)!.Message}")
            .FirstOrDefault();

    /// <summary>The table as CSV: one row per setting - the values, then the mean of every number, then the failures.</summary>
    public static string ToCsv(SweepPlan plan, SweepResult result)
    {
        static string Cell(string text) => text.IndexOfAny([',', '"', '\n']) >= 0 ? $"\"{text.Replace("\"", "\"\"")}\"" : text;
        var lines = new List<string>
        {
            string.Join(",", plan.Axes.Select(a => Cell(a.Parameter.Label))
                .Concat(plan.Columns.Select(c => Cell($"mean {c.Header}"))).Append("failed images"))
        };
        foreach (SweepRow row in result.Rows)
        {
            lines.Add(string.Join(",", row.Values.Select(v => Cell(SweepValues.Format(v)))
                .Concat(row.Means.Select(m => m is { } value ? value.ToString("R", CultureInfo.InvariantCulture) : ""))
                .Append(row.Failed.ToString(CultureInfo.InvariantCulture))));
        }
        return string.Join(Environment.NewLine, lines) + Environment.NewLine;
    }
}
