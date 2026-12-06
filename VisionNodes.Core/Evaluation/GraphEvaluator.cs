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
    /// <param name="maxParallelism">
    /// How many nodes may compute AT THE SAME TIME: 1 = one after another (the batch runner, which already runs
    /// several images at once); more = independent branches in parallel (the editor).
    /// </param>
    public static EvaluationStats Evaluate(GraphSnapshot snapshot, EvaluationCache cache, CancellationToken cancellationToken = default,
        int maxParallelism = 1)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxParallelism, 1);

        // Release results of deleted nodes first: they will never be shown again.
        cache.RemoveAllExcept(snapshot.Nodes.Select(n => n.Id).ToHashSet());

        List<Node> order = TopologicalSort.Layers(snapshot.Nodes, snapshot.Connections).SelectMany(layer => layer).ToList();
        long runStarted = Stopwatch.GetTimestamp(); // the profile's time axis: when each node started in this run
        return maxParallelism == 1 || order.Count < 2
            ? EvaluateInOrder(snapshot, cache, order, runStarted, cancellationToken)
            : EvaluateInParallel(snapshot, cache, order, maxParallelism, runStarted, cancellationToken);
    }

    /// <summary>One node after another, in topological order: every input is ready when its node's turn comes.</summary>
    private static EvaluationStats EvaluateInOrder(GraphSnapshot snapshot, EvaluationCache cache, List<Node> order,
        long runStarted, CancellationToken cancellationToken)
    {
        int computed = 0, reused = 0;
        foreach (Node node in order)
        {
            // Checked between nodes: a node is the smallest unit of work we can abandon.
            cancellationToken.ThrowIfCancellationRequested();
            if (EvaluateNode(snapshot, node, cache, runStarted, cancellationToken))
            {
                computed++;
            }
            else
            {
                reused++;
            }
        }
        return new EvaluationStats(computed, reused);
    }

    /// <summary>
    /// Independent branches at the same time ("dataflow"): every node starts as soon as ALL the nodes it reads
    /// from have finished, and at most <paramref name="maxParallelism"/> nodes compute at once.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Why not layer by layer (Parallel.ForEach over TopologicalSort.Layers): a layer is a BARRIER - the next
    /// layer waits for the slowest node of this one, even nodes that do not depend on it. Here a fast branch
    /// runs on while a slow one is still busy.
    /// </para>
    /// <para>
    /// How: one Task per node, created in topological order, so the Tasks of its inputs exist already. Each
    /// awaits them (Task.WhenAll), then a free place in the SemaphoreSlim (the limit), then computes. Awaiting
    /// does not block a thread: a waiting node costs nothing until its inputs are done.
    /// </para>
    /// <para>
    /// The limit matters: OpenCV already splits big operations over its own threads INSIDE a node, so "as many
    /// nodes as cores" would oversubscribe the CPU - and every running node holds its images in memory.
    /// </para>
    /// <para>
    /// This method itself is synchronous (callers run it on a background thread) and waits for ALL Tasks before
    /// it returns - also when cancelled or when something throws. So no node is still writing into the cache
    /// after Evaluate returned; the session relies on that before it lets the next run in.
    /// </para>
    /// </remarks>
    private static EvaluationStats EvaluateInParallel(GraphSnapshot snapshot, EvaluationCache cache, List<Node> order,
        int maxParallelism, long runStarted, CancellationToken cancellationToken)
    {
        // Which nodes each node reads from (several wires from one node count once).
        ILookup<Guid, Guid> inputsOf = snapshot.Connections
            .Select(c => (c.TargetNodeId, c.SourceNodeId))
            .Distinct()
            .ToLookup(c => c.TargetNodeId, c => c.SourceNodeId);

        using var places = new SemaphoreSlim(maxParallelism, maxParallelism);
        var done = new Dictionary<Guid, Task>(order.Count);
        int computed = 0, reused = 0;

        foreach (Node node in order)
        {
            Task[] inputs = inputsOf[node.Id].Select(id => done[id]).ToArray();
            // Task.Run: the first await below may complete at once (no inputs, a free place) - without Task.Run
            // the node would then compute right here, in this loop, and hold up starting the other branches.
            done[node.Id] = Task.Run(async () =>
            {
                await Task.WhenAll(inputs).ConfigureAwait(false); // an input cancelled -> this one is cancelled too
                await places.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    bool wasComputed = EvaluateNode(snapshot, node, cache, runStarted, cancellationToken);
                    // Interlocked: two nodes finishing at once must not lose a count ("count++" is read + write).
                    Interlocked.Increment(ref wasComputed ? ref computed : ref reused);
                }
                finally
                {
                    places.Release();
                }
            }, cancellationToken);
        }

        // Waits for EVERY task (WhenAll completes only when all of them have), then rethrows: the cancellation
        // as OperationCanceledException, like the sequential loop. GetResult instead of .Wait(): it throws the
        // exception itself, not wrapped in an AggregateException.
        Task.WhenAll(done.Values).GetAwaiter().GetResult();
        return new EvaluationStats(computed, reused);
    }

    /// <summary>
    /// One node: reuse its cached result if nothing it depends on changed, otherwise compute it. All its inputs
    /// must be up to date already. Returns true when it was computed.
    /// </summary>
    private static bool EvaluateNode(GraphSnapshot snapshot, Node node, EvaluationCache cache, long runStarted,
        CancellationToken cancellationToken)
    {
        // Every upstream node already has its up-to-date entry, so its stamp tells whether its result changed.
        InputBinding[] bindings = BindInputs(snapshot, node, cache);

        CacheEntry? existing = cache.GetEntry(node.Id);
        if (existing is not null && existing.IsValidFor(node.Version, bindings))
        {
            return false;
        }

        CacheEntry entry = Compute(snapshot, node, bindings, cache, runStarted, cancellationToken);
        cache.Replace(node.Id, entry);
        return true;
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
                if (node.Inputs[i].Optional)
                {
                    continue; // allowed to stay empty: the node gets no value there
                }
                return Finished(NodeStatus.Skipped, $"Input '{portName}' is not connected.");
            }

            CacheEntry? upstream = cache.GetEntry(binding.SourceNodeId);
            object? value = upstream?.Outputs.GetValueOrDefault(binding.SourcePortId);
            if (value is null)
            {
                return Finished(NodeStatus.Skipped, upstream?.Outcome.Status switch
                {
                    NodeStatus.Bypassed => $"Input '{portName}' has no value (the node before it is bypassed and passes nothing to this output).",
                    // Succeeded, yet nothing there: an output its settings switch off (Video's Moving objects with Background None).
                    NodeStatus.Succeeded => $"Input '{portName}' has no value: the node before it gives nothing on this output with its settings (e.g. Background: None).",
                    _ => $"Input '{portName}' has no value (upstream node did not succeed)."
                });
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
        return Finished(NodeStatus.Succeeded, outputs.Note, outputs.Values, duration);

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

    /// <summary>Every declared output must be set (an optional one may stay empty) and must match its port type.</summary>
    private static string? ValidateOutputs(GraphSnapshot snapshot, Node node, NodeOutputs outputs)
    {
        foreach (PortDefinition port in node.Outputs)
        {
            if (!outputs.Values.TryGetValue(port.Id, out object? value))
            {
                if (port.Optional)
                {
                    continue;
                }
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
