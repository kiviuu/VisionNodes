using System.Diagnostics;
using OpenCvSharp;
using VisionNodes.Core.Model;

namespace VisionNodes.Core.Evaluation;

/// <summary>
/// Background evaluation for the interactive editor: "the latest request wins".
/// </summary>
/// <remarks>
/// <para>Typical use from a ViewModel (UI thread):</para>
/// <code>
/// using EvaluationReport? report = await _session.EvaluateAsync(_graph, selectedOutput);
/// if (report is null)
/// {
///     return; // a newer request replaced this one; its own await will deliver
/// }
/// // back on the UI thread here, safe to update bindings
/// </code>
/// <para>
/// Being replaced is an EXPECTED, frequent outcome (dragging a slider replaces requests many times
/// per second), so it is reported as null, not as an exception - the same rule as ConnectResult.
/// Exceptions are reserved for real problems; OperationCanceledException is thrown only when the
/// CALLER's own token was cancelled (the standard .NET convention).
/// </para>
/// <para>
/// Guarantees:
/// <list type="bullet">
/// <item>a new request cancels the previous one (no CPU wasted on results nobody will see),</item>
/// <item>only one evaluation touches the cache at a time (SemaphoreSlim),</item>
/// <item>a superseded request never delivers a report (so an old image cannot overwrite a newer one),</item>
/// <item>reports contain copies, so the UI never shares a Mat with the background thread.</item>
/// </list>
/// </para>
/// </remarks>
public sealed class EvaluationSession : IAsyncDisposable
{
    private readonly int _thumbnailSize;

    // Execution state; touched ONLY by the run that holds _runLock.
    private readonly EvaluationCache _cache = new();
    private readonly Dictionary<OutputRef, CachedThumbnail> _thumbnails = new();

    // SemaphoreSlim(1, 1) used as an ASYNC lock. A C# "lock" cannot be used here: it is tied
    // to the thread that took it, and code after "await" may continue on a different thread,
    // so the compiler forbids "await" inside a lock block. WaitAsync also lets a waiting
    // request be cancelled while it waits.
    private readonly SemaphoreSlim _runLock = new(1, 1);

    // Protects _current and _disposed. Held only for a few instructions, never across await.
    private readonly object _gate = new();
    private CancellationTokenSource? _current;
    private bool _disposed;

    /// <param name="thumbnailSize">Longer side of node preview thumbnails, in pixels.</param>
    private int _maxParallelism = 1;

    /// <summary>
    /// How many nodes of one evaluation may compute at the same time (independent branches); 1 = one after
    /// another. May be changed while a run is going on: it applies from the next run.
    /// </summary>
    /// <remarks>Volatile: written on the UI thread, read by the background run - always the newest value.</remarks>
    public int MaxParallelism
    {
        get => Volatile.Read(ref _maxParallelism);
        set => Volatile.Write(ref _maxParallelism, Math.Max(1, value));
    }

    public EvaluationSession(int thumbnailSize = 256)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(thumbnailSize, 16);
        _thumbnailSize = thumbnailSize;
    }

    /// <summary>
    /// Evaluates the current state of <paramref name="graph"/> in the background.
    /// Must be called on the thread that edits the graph (the UI thread).
    /// </summary>
    /// <param name="fullResolutionOutput">Output to copy in full size (the main viewer), or null.</param>
    /// <returns>The report, or null when a newer request replaced this one.</returns>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> (the caller's token) fired.</exception>
    public Task<EvaluationReport?> EvaluateAsync(Graph graph, OutputRef? fullResolutionOutput = null,
        CancellationToken cancellationToken = default) =>
        EvaluateAsync(graph, fullResolutionOutput is { } output ? [output] : [], cancellationToken);

    /// <summary>
    /// Like the overload above, with SEVERAL outputs in full size - e.g. an image and the mask drawn over it.
    /// One evaluation, so both come from the same state of the graph (two calls could see two different states).
    /// </summary>
    /// <param name="fullResolutionOutputs">Outputs to copy in full size; may be empty.</param>
    public async Task<EvaluationReport?> EvaluateAsync(Graph graph, IReadOnlyCollection<OutputRef> fullResolutionOutputs,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentNullException.ThrowIfNull(fullResolutionOutputs);

        // Our own copy, taken on the caller's thread: the caller may reuse its collection while we run.

        // Everything before the first "await" runs synchronously on the CALLER's thread.
        // That is why the snapshot is taken here: on the UI thread, while nobody else
        // can be editing the graph.
        // Ground truth nodes read the file of the image the editor shows: tell them which one before the snapshot.
        Nodes.IO.GroundTruthNode.FollowPreview(graph);
        GraphSnapshot snapshot = graph.CreateSnapshot();

        // Our own copy, taken on the caller's thread: the caller may reuse its collection while we run.
        // An output of a group means the real output behind it (groups are expanded in the snapshot).
        var wanted = fullResolutionOutputs.Select(snapshot.ResolveAlias).ToHashSet();

        // Linked: cancelled when EITHER the caller's token fires OR we cancel it ourselves.
        var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        CancellationTokenSource? previous;
        lock (_gate)
        {
            if (_disposed)
            {
                cts.Dispose();
                throw new ObjectDisposedException(nameof(EvaluationSession));
            }
            previous = _current;
            _current = cts;
        }

        // Cancel the previous request OUTSIDE the lock: Cancel() runs callbacks (task
        // continuations) synchronously, and running foreign code while holding a lock
        // is a classic recipe for deadlocks.
        // Each CTS is disposed exactly once, by whoever takes it out of _current.
        // Disposing after Cancel is safe: the token stays "cancelled" forever.
        previous?.Cancel();
        previous?.Dispose();

        CancellationToken token = cts.Token;

        // Wait for the previous run to leave the cache. If a newer request arrives meanwhile,
        // WaitAsync is cancelled. ConfigureAwaitOptions.SuppressThrowing (.NET 8+) means:
        // "do not throw when the awaited task is cancelled, just continue" - we then look at the
        // task's state ourselves. No exception is created for this frequent, expected case.
        Task wait = _runLock.WaitAsync(token);
        await wait.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        if (wait.IsCanceled)
        {
            return Superseded(cancellationToken); // the semaphore was NOT acquired, so no Release
        }

        try
        {
            // Task.Run moves the CPU-heavy work to a thread-pool thread, so the UI thread
            // stays free to draw and react to input.
            // ConfigureAwait(false): library code does not need to come back to the UI
            // thread. The CALLER's own await (without ConfigureAwait) still does.
            EvaluationReport? report = await Task.Run(() => TryRun(snapshot, wanted, token))
                .ConfigureAwait(false);

            // Finished, but meanwhile a newer request arrived: do not deliver a stale image.
            if (report is not null && token.IsCancellationRequested)
            {
                report.Dispose();
                report = null;
            }
            return report ?? Superseded(cancellationToken);
        }
        finally
        {
            _runLock.Release();
        }
    }

    /// <summary>
    /// Outcome of a request that did not produce a report: an exception if the CALLER cancelled
    /// (standard .NET behaviour), otherwise null ("replaced by a newer request", not an error).
    /// </summary>
    private static EvaluationReport? Superseded(CancellationToken callerToken)
    {
        callerToken.ThrowIfCancellationRequested();
        return null;
    }

    /// <summary>
    /// Runs on the thread pool. Catches our own cancellation INSIDE our code, so the exception
    /// never travels into the framework's Task machinery. That matters for debugging: with
    /// "Just My Code", Visual Studio stops on every exception that leaves user code uncaught
    /// ("user-unhandled"), even if the framework handles it a moment later.
    /// </summary>
    private EvaluationReport? TryRun(GraphSnapshot snapshot, HashSet<OutputRef> fullResolutionOutputs, CancellationToken token)
    {
        try
        {
            return Run(snapshot, fullResolutionOutputs, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return null;
        }
    }

    /// <summary>
    /// Cancels the running evaluation, waits for it to stop and releases all images.
    /// Async because waiting for a long node (seconds) must not freeze the UI thread.
    /// Reports already handed out stay valid: they own their own copies.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        CancellationTokenSource? current;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            current = _current;
            _current = null;
        }
        current?.Cancel();
        current?.Dispose();

        // Wait until the running evaluation (if any) has left the cache, then never release:
        // nobody may touch the cache after this point.
        await _runLock.WaitAsync().ConfigureAwait(false);
        _cache.Dispose();
        foreach (CachedThumbnail thumbnail in _thumbnails.Values)
        {
            thumbnail.Image.Dispose();
        }
        _thumbnails.Clear();
    }

    /// <summary>Runs on a thread-pool thread while holding _runLock.</summary>
    private EvaluationReport Run(GraphSnapshot snapshot, HashSet<OutputRef> fullResolutionOutputs, CancellationToken token)
    {
        long started = Stopwatch.GetTimestamp();
        long stampBefore = _cache.LastStamp; // entries stamped later were computed in THIS run
        int parallelism = MaxParallelism; // one value for the whole run (the report says which)
        EvaluationStats stats = GraphEvaluator.Evaluate(snapshot, _cache, token, parallelism);
        TimeSpan elapsed = Stopwatch.GetElapsedTime(started);
        token.ThrowIfCancellationRequested();

        var outcomes = new Dictionary<Guid, NodeOutcome>();
        var durations = new Dictionary<Guid, TimeSpan>();
        var thumbnails = new Dictionary<OutputRef, Mat>();
        var numbers = new Dictionary<OutputRef, double>();
        var tables = new Dictionary<OutputRef, MeasurementTable>();
        var fullResolution = new Dictionary<OutputRef, Mat>();
        try
        {
            var usedThumbnails = new HashSet<OutputRef>();
            foreach (Node node in snapshot.Nodes)
            {
                CacheEntry? entry = _cache.GetEntry(node.Id);
                if (entry is null)
                {
                    continue;
                }
                outcomes.Add(node.Id, entry.Outcome);
                if (_cache.GetDuration(node.Id) is { } duration)
                {
                    durations.Add(node.Id, duration);
                }

                foreach (PortDefinition port in node.Outputs)
                {
                    var key = new OutputRef(node.Id, port.Id);
                    switch (entry.Outputs.GetValueOrDefault(port.Id))
                    {
                        case double number:
                            numbers.Add(key, number);
                            break;
                        case MeasurementTable table:
                            tables.Add(key, table); // immutable: shared, not copied
                            break;
                        case Mat image:
                            usedThumbnails.Add(key);
                            // Clone of a ~256 px thumbnail costs microseconds; the resize
                            // itself happens only when the node was recomputed.
                            thumbnails.Add(key, GetThumbnail(key, port.Type, image, entry.Stamp).Clone());
                            if (fullResolutionOutputs.Contains(key))
                            {
                                fullResolution.Add(key, image.Clone());
                            }
                            break;
                    }
                }
            }
            DropUnusedThumbnails(usedThumbnails);

            return new EvaluationReport(stats, elapsed, outcomes, durations, thumbnails, numbers, tables, fullResolution)
            {
                Aliases = snapshot.OutputAliases,
                GroupMembers = snapshot.GroupMembers,
                Timings = Timings(snapshot, stampBefore),
                CacheBytes = _cache.TotalBytes,
                MaxParallelism = parallelism,
                OpenCvThreads = Cv2.GetNumThreads()
            };
        }
        catch
        {
            // The report was never created, so its copies are still ours to free.
            foreach (Mat image in thumbnails.Values.Concat(fullResolution.Values))
            {
                image.Dispose();
            }
            throw;
        }
    }

    /// <summary>
    /// Returns the session's own thumbnail for an output, recreating it only when the
    /// cache entry changed. Same stamp idea as in the cache: equal stamp = same image.
    /// </summary>
    /// <summary>The profile: every node with a cache entry, in the order the run went through them.</summary>
    private List<NodeTiming> Timings(GraphSnapshot snapshot, long stampBefore) =>
        TopologicalSort.Layers(snapshot.Nodes, snapshot.Connections)
            .SelectMany(layer => layer)
            .Select(node => (node.Id, Entry: _cache.GetEntry(node.Id)))
            .Where(x => x.Entry is not null)
            .Select(x => new NodeTiming(x.Id, x.Entry!.Outcome.Status, x.Entry.Stamp > stampBefore, x.Entry.Started,
                x.Entry.Outcome.Status is NodeStatus.Skipped or NodeStatus.Bypassed ? TimeSpan.Zero : x.Entry.Duration,
                x.Entry.ThreadId, x.Entry.OutputBytes))
            .ToList();

    private Mat GetThumbnail(OutputRef key, PortType type, Mat source, long stamp)
    {
        if (_thumbnails.TryGetValue(key, out CachedThumbnail? cached))
        {
            if (cached.Stamp == stamp)
            {
                return cached.Image;
            }
            cached.Image.Dispose();
        }

        Mat image = Thumbnails.Create(source, type, _thumbnailSize);
        _thumbnails[key] = new CachedThumbnail(stamp, image);
        return image;
    }

    private void DropUnusedThumbnails(HashSet<OutputRef> used)
    {
        foreach (OutputRef key in _thumbnails.Keys.Where(k => !used.Contains(k)).ToList())
        {
            _thumbnails[key].Image.Dispose();
            _thumbnails.Remove(key);
        }
    }

    private sealed record CachedThumbnail(long Stamp, Mat Image);
}
