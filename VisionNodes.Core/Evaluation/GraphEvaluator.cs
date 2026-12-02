using System.Diagnostics;
using VisionNodes.Core.Model;

namespace VisionNodes.Core.Evaluation;

/// <summary>
/// Evaluates a graph node by node, in topological order, reusing cached results
/// of nodes whose parameters and inputs did not change.
/// </summary>
/// <remarks>
/// <para>
/// Error policy: one failing node does not stop the evaluation. It is marked Failed,
/// everything downstream of it is Skipped, and independent branches still run.
/// The editor can then show a red node and keep the rest of the previews alive.
/// Only cancellation aborts the whole run.
/// </para>
/// <para>
/// Cancellation keeps the cache consistent: nodes finished before the cancellation stay
/// cached (their work is not wasted), the node that was running keeps its previous entry,
/// and the next evaluation simply continues from there.
/// </para>
/// </remarks>
public static class GraphEvaluator
{
    /// <summary>
    /// One-shot evaluation without reuse: computes everything into a new cache.
    /// The caller owns (and must dispose) the returned cache.
    /// </summary>
    public static EvaluationCache Evaluate(Graph graph, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(graph);

        var cache = new EvaluationCache();
        try
        {
            Evaluate(graph.CreateSnapshot(), cache, cancellationToken);
            return cache;
        }
        catch
        {
            // The caller never receives the cache, so we must free the Mats computed so far.
            cache.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Incremental evaluation: brings <paramref name="cache"/> up to date with <paramref name="snapshot"/>,
    /// recomputing only nodes whose parameters, connections or upstream results changed.
    /// </summary>
    public static EvaluationStats Evaluate(GraphSnapshot snapshot, EvaluationCache cache, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(cache);

        // Release results of deleted nodes first: they will never be shown again.
        cache.RemoveAllExcept(snapshot.Nodes.Select(n => n.Id).ToHashSet());

        int computed = 0;
        int reused = 0;
        long runStarted = Stopwatch.GetTimestamp(); // the profile's time axis: when each node started in this run
        foreach (Node node in TopologicalSort.Layers(snapshot.Nodes, snapshot.Connections).SelectMany(layer => layer))
        {
            // Checked between nodes: a node is the smallest unit of work we can abandon.
            cancellationToken.ThrowIfCancellationRequested();

            // Because of the topological order, every upstream node already has its
            // up-to-date entry, so its stamp tells whether its result changed in this run.
            InputBinding[] bindings = BindInputs(snapshot, node, cache);

            CacheEntry? existing = cache.GetEntry(node.Id);
            if (existing is not null && existing.IsValidFor(node.Version, bindings))
            {
                reused++;
                continue;
            }

            CacheEntry entry = Compute(snapshot, node, bindings, cache, runStarted, cancellationToken);
            cache.Replace(node.Id, entry);
            computed++;
        }

        return new EvaluationStats(computed, reused);
    }

    private static InputBinding[] BindInputs(GraphSnapshot snapshot, Node node, EvaluationCache cache)
    {
        var bindings = new InputBinding[node.Inputs.Count];
        for (int i = 0; i < bindings.Length; i++)
        {
            PortDefinition input = node.Inputs[i];
            Connection? connection = snapshot.GetInputConnection(node.Id, input.Id);
            bindings[i] = connection is null
                ? new InputBinding(input.Id, Guid.Empty, "", 0)
                : new InputBinding(input.Id, connection.SourceNodeId, connection.SourcePortId,
                    cache.GetEntry(connection.SourceNodeId)?.Stamp ?? 0);
        }
        return bindings;
    }

    private static CacheEntry Compute(GraphSnapshot snapshot, Node node, InputBinding[] bindings, EvaluationCache cache,
        long runStarted, CancellationToken cancellationToken)
    {
        // For the profile: when this node started, counted from the start of the run, and on which thread.
        TimeSpan start = Stopwatch.GetElapsedTime(runStarted);
        int thread = Environment.CurrentManagedThreadId;
        if (node.IsBypassed)
        {
            return Bypass(node, bindings, cache) with { Started = start, ThreadId = thread };
        }

        // 1. Gather input values from upstream entries.
        var inputValues = new Dictionary<string, object>(StringComparer.Ordinal);
        for (int i = 0; i < bindings.Length; i++)
        {
            InputBinding binding = bindings[i];
            string portName = node.Inputs[i].DisplayName;
            if (binding.SourceNodeId == Guid.Empty)
            {
                return Finished(NodeStatus.Skipped, $"Input '{portName}' is not connected.");
            }

            CacheEntry? upstream = cache.GetEntry(binding.SourceNodeId);
            object? value = upstream?.Outputs.GetValueOrDefault(binding.SourcePortId);
            if (value is null)
            {
                return Finished(NodeStatus.Skipped, upstream?.Outcome.Status == NodeStatus.Bypassed
                    ? $"Input '{portName}' has no value (the node before it is bypassed and passes nothing to this output)."
                    : $"Input '{portName}' has no value (upstream node did not succeed).");
            }
            inputValues.Add(binding.PortId, value);
        }

        var inputs = new NodeInputs(node, inputValues);
        var outputs = new NodeOutputs(node, inputs);

        // 2. Run the node. Any exception (except our cancellation) becomes a Failed outcome.
        // Stopwatch.GetTimestamp + GetElapsedTime: the high-resolution timer without allocating a
        // Stopwatch object per node.
        long started = Stopwatch.GetTimestamp();
        string? error;
        try
        {
            node.Evaluate(inputs, outputs, cancellationToken);
            error = ValidateOutputs(snapshot, node, outputs);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            DisposeAll(outputs);
            throw;
        }
        catch (Exception ex)
        {
            error = ex.Message;
        }
        TimeSpan duration = Stopwatch.GetElapsedTime(started);

        // 3. Partial outputs of a failed node are useless and nobody else references them.
        if (error is not null)
        {
            DisposeAll(outputs);
            return Finished(NodeStatus.Failed, error, duration: duration);
        }
        return Finished(NodeStatus.Succeeded, null, outputs.Values, duration);

        // Local function: captures node, bindings and cache from the enclosing method,
        // so the three exits above stay one-liners.
        CacheEntry Finished(NodeStatus status, string? message, IReadOnlyDictionary<string, object>? values = null,
            TimeSpan duration = default) => new()
        {
            NodeVersion = node.Version,
            Inputs = bindings,
            Stamp = cache.NextStamp(),
            Outcome = new NodeOutcome(status, message),
            Outputs = values ?? new Dictionary<string, object>(),
            Duration = duration,
            Started = start,
            ThreadId = thread,
            OutputBytes = CacheEntry.BytesOf(values)
        };
    }

    /// <summary>
    /// A bypassed node: every output gets a COPY of what arrives at its pass-through input (Node.GetBypassInput);
    /// outputs without one stay empty. Copies, not the same Mat: every cache entry owns and disposes its own
    /// images - one Mat in two entries would be freed twice. Numbers and tables are immutable and shared.
    /// </summary>
    private static CacheEntry Bypass(Node node, InputBinding[] bindings, EvaluationCache cache)
    {
        var values = new Dictionary<string, object>(StringComparer.Ordinal);
        var empty = new List<string>();
        try
        {
            foreach (PortDefinition output in node.Outputs)
            {
                object? value = node.GetBypassInput(output) is { } input
                    ? ValueAt(Array.Find(bindings, b => b.PortId == input.Id))
                    : null;
                if (value is null)
                {
                    empty.Add(output.DisplayName);
                    continue;
                }
                values.Add(output.Id, value is OpenCvSharp.Mat mat ? mat.Clone() : value);
            }
        }
        catch
        {
            // A failed copy (out of memory): free the copies made so far, nobody else will.
            foreach (object value in values.Values)
            {
                (value as IDisposable)?.Dispose();
            }
            throw;
        }

        string message = empty.Count == 0
            ? "Bypassed: passes its input on unchanged."
            : values.Count == 0
                ? "Bypassed: nothing to pass on (an input is not connected, or no input carries this kind of data)."
                : $"Bypassed: passes its input on; no data for {string.Join(", ", empty.Select(n => $"'{n}'"))}.";
        return new CacheEntry
        {
            NodeVersion = node.Version,
            Inputs = bindings,
            Stamp = cache.NextStamp(),
            Outcome = new NodeOutcome(NodeStatus.Bypassed, message),
            Outputs = values,
            OutputBytes = CacheEntry.BytesOf(values)
        };

        // Unconnected input (or none found: Array.Find gives the default struct) -> SourceNodeId is Guid.Empty.
        object? ValueAt(InputBinding binding) =>
            binding.SourceNodeId != Guid.Empty
                ? cache.GetEntry(binding.SourceNodeId)?.Outputs.GetValueOrDefault(binding.SourcePortId)
                : null;
    }

    /// <summary>Every declared output must be set and must match its port type.</summary>
    private static string? ValidateOutputs(GraphSnapshot snapshot, Node node, NodeOutputs outputs)
    {
        foreach (PortDefinition port in node.Outputs)
        {
            if (!outputs.Values.TryGetValue(port.Id, out object? value))
            {
                return $"Output '{port.DisplayName}' was not produced.";
            }
            // The CURRENT type: a blur fed with a colour image must produce colour (Image), fed with a
            // gray image it must produce gray (GrayImage) - the declared type alone cannot tell.
            string? problem = PortValueValidator.Validate(snapshot.GetOutputType(node.Id, port.Id), value);
            if (problem is not null)
            {
                return $"Output '{port.DisplayName}': {problem}.";
            }
        }
        return null;
    }

    private static void DisposeAll(NodeOutputs outputs)
    {
        foreach (object value in outputs.Values.Values)
        {
            (value as IDisposable)?.Dispose();
        }
    }
}
