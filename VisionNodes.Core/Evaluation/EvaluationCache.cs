using OpenCvSharp;

namespace VisionNodes.Core.Evaluation;

/// <summary>
/// Execution state of a graph: the latest outcome and outputs of every node.
/// Kept between evaluations so unchanged nodes are not computed again.
/// </summary>
/// <remarks>
/// <para>
/// This is the "execution state" kept apart from the graph definition. One graph can have
/// many caches: the editor keeps one for its whole lifetime, the batch pipeline creates
/// one per processed image (per worker thread).
/// </para>
/// <para>
/// Owns every output Mat. A Mat is a small managed object pointing to a large NATIVE buffer
/// (a 12 Mpx RGB image is ~36 MB). The garbage collector sees only the small object and has
/// no reason to hurry, so in batch mode memory runs out long before it collects.
/// Deterministic Dispose is the only reliable way: always dispose the cache (or use <c>using</c>).
/// </para>
/// <para>
/// Not thread-safe: only one evaluation may use a cache at a time. Mats returned by
/// <see cref="GetImage"/> are borrowed and stay valid only until the next evaluation
/// (which may replace them) or Dispose.
/// </para>
/// </remarks>
public sealed class EvaluationCache : IDisposable
{
    // Several nodes may be computed AT THE SAME TIME (GraphEvaluator, parallel branches): one finishes and stores
    // its entry while another looks up the entries of its inputs. A Dictionary is not safe for that - even
    // reading while another thread writes can see it half-resized. So every access takes this lock. It is held
    // for a few instructions only (never while a node computes), so the threads hardly ever wait for it.
    // (ConcurrentDictionary would work too; one plain lock keeps "replace + dispose the old entry" atomic.)
    private readonly object _gate = new();
    private readonly Dictionary<Guid, CacheEntry> _entries = new();
    private long _lastStamp;
    private bool _disposed;

    public NodeOutcome? GetOutcome(Guid nodeId) => GetEntry(nodeId)?.Outcome;

    /// <summary>Borrowed image output, or null if the node did not produce it.</summary>
    public Mat? GetImage(Guid nodeId, string portId) => GetValue(nodeId, portId) as Mat;

    public double? GetNumber(Guid nodeId, string portId) => GetValue(nodeId, portId) is double number ? number : null;

    /// <summary>A table output (immutable, may be kept after the cache changes), or null.</summary>
    public MeasurementTable? GetTable(Guid nodeId, string portId) => GetValue(nodeId, portId) as MeasurementTable;

    /// <summary>
    /// How long the node took when it was last COMPUTED - also when this evaluation reused the result, because
    /// that is the node's cost. Null when the node did not run (skipped, bypassed) or is unknown.
    /// </summary>
    public TimeSpan? GetDuration(Guid nodeId) =>
        GetEntry(nodeId) is { } entry && entry.Outcome.Status is not (NodeStatus.Skipped or NodeStatus.Bypassed)
            ? entry.Duration
            : null;

    internal CacheEntry? GetEntry(Guid nodeId)
    {
        lock (_gate)
        {
            return _entries.GetValueOrDefault(nodeId);
        }
    }

    /// <summary>
    /// Unique, ever-growing id for a freshly computed entry. Interlocked: "read, add 1, write back" as ONE step,
    /// so two nodes finishing at the same moment never get the same stamp.
    /// </summary>
    internal long NextStamp() => Interlocked.Increment(ref _lastStamp);

    /// <summary>The newest stamp so far: entries with a higher one were computed after this moment.</summary>
    internal long LastStamp => Interlocked.Read(ref _lastStamp);

    /// <summary>Bytes of image data held by all cached results (what the cache costs in native memory).</summary>
    public long TotalBytes
    {
        get
        {
            lock (_gate)
            {
                return _entries.Values.Sum(entry => entry.OutputBytes);
            }
        }
    }

    /// <summary>Stores a new entry; the previous entry's Mats are released.</summary>
    /// <remarks>
    /// Safe while other nodes run: the old entry of THIS node is read only by this node's consumers, and they
    /// start only after this node has finished (GraphEvaluator waits for every input).
    /// </remarks>
    internal void Replace(Guid nodeId, CacheEntry entry)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_entries.TryGetValue(nodeId, out CacheEntry? old))
            {
                old.DisposeOutputs();
            }
            _entries[nodeId] = entry;
        }
    }

    /// <summary>Drops entries of nodes that are no longer in the graph.</summary>
    internal void RemoveAllExcept(IReadOnlySet<Guid> nodeIds)
    {
        lock (_gate)
        {
            // ToList: we cannot remove from a Dictionary while enumerating it.
            foreach (Guid nodeId in _entries.Keys.Where(id => !nodeIds.Contains(id)).ToList())
            {
                _entries[nodeId].DisposeOutputs();
                _entries.Remove(nodeId);
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            foreach (CacheEntry entry in _entries.Values)
            {
                entry.DisposeOutputs();
            }
            _entries.Clear();
        }
    }

    private object? GetValue(Guid nodeId, string portId)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _entries.TryGetValue(nodeId, out CacheEntry? entry)
                ? entry.Outputs.GetValueOrDefault(portId)
                : null;
        }
    }
}

/// <summary>
/// What an input port was connected to when a node was computed.
/// <see cref="SourceStamp"/> identifies the exact upstream result that was used.
/// An unconnected input is recorded as (portId, Guid.Empty, "", 0).
/// </summary>
internal readonly record struct InputBinding(string PortId, Guid SourceNodeId, string SourcePortId, long SourceStamp);

/// <summary>Result of one computation of one node, plus what it was computed FROM.</summary>
// A record (not a plain class): "entry with { Started = ... }" makes a copy with a few values changed.
internal sealed record CacheEntry
{
    public required long NodeVersion { get; init; }

    public required InputBinding[] Inputs { get; init; }

    /// <summary>Changes every time the node is recomputed, so downstream nodes can tell.</summary>
    public required long Stamp { get; init; }

    public required NodeOutcome Outcome { get; init; }

    public required IReadOnlyDictionary<string, object> Outputs { get; init; }

    /// <summary>How long the node's own Evaluate took (zero for a skipped node, which did not run).</summary>
    public TimeSpan Duration { get; init; }

    /// <summary>When the node started, counted from the start of the run that computed it (profile).</summary>
    public TimeSpan Started { get; init; }

    /// <summary>The managed thread that computed it (profile).</summary>
    public int ThreadId { get; init; }

    /// <summary>Bytes of image data in <see cref="Outputs"/> (profile, memory).</summary>
    public long OutputBytes { get; init; }

    /// <summary>Pixel data of the Mats among the values: rows x columns x bytes per pixel.</summary>
    public static long BytesOf(IReadOnlyDictionary<string, object>? values) =>
        values?.Values.OfType<OpenCvSharp.Mat>().Sum(mat => mat.IsDisposed ? 0 : (long)mat.Total() * mat.ElemSize()) ?? 0;

    /// <summary>
    /// The entry is still valid when the node's parameters did not change AND every input is
    /// connected to the same port AND that port still holds the same result (same stamp).
    /// </summary>
    public bool IsValidFor(long nodeVersion, InputBinding[] inputs) =>
        NodeVersion == nodeVersion && Inputs.AsSpan().SequenceEqual(inputs);

    public void DisposeOutputs()
    {
        foreach (object value in Outputs.Values)
        {
            (value as IDisposable)?.Dispose();
        }
    }
}
