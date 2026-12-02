using OpenCvSharp;

namespace VisionNodes.Core.Evaluation;

/// <summary>Identifies one output port of one node.</summary>
public readonly record struct OutputRef(Guid NodeId, string PortId);

/// <summary>
/// What the editor needs to display after one evaluation: outcomes, numbers,
/// thumbnails of every image output and, optionally, some outputs in full resolution.
/// </summary>
/// <remarks>
/// <para>
/// Every Mat in the report is a COPY owned by the report, never a Mat from the cache.
/// That is the whole point: the UI may draw from the report for as long as it likes,
/// while the next evaluation runs in the background and freely replaces cache entries.
/// Sharing cache Mats with the UI would mean the background thread could dispose an
/// image in the middle of drawing it.
/// </para>
/// <para>
/// The UI keeps the latest report and disposes the previous one when a new one arrives.
/// </para>
/// </remarks>
public sealed class EvaluationReport : IDisposable
{
    private readonly IReadOnlyDictionary<Guid, NodeOutcome> _outcomes;
    private readonly IReadOnlyDictionary<OutputRef, Mat> _thumbnails;
    private readonly IReadOnlyDictionary<OutputRef, double> _numbers;
    private readonly IReadOnlyDictionary<Guid, TimeSpan> _durations;
    private readonly IReadOnlyDictionary<OutputRef, MeasurementTable> _tables;
    private readonly Dictionary<OutputRef, Mat> _fullResolution; // not read-only: Take removes entries
    private bool _disposed;

    internal EvaluationReport(
        EvaluationStats stats,
        TimeSpan elapsed,
        IReadOnlyDictionary<Guid, NodeOutcome> outcomes,
        IReadOnlyDictionary<Guid, TimeSpan> durations,
        IReadOnlyDictionary<OutputRef, Mat> thumbnails,
        IReadOnlyDictionary<OutputRef, double> numbers,
        IReadOnlyDictionary<OutputRef, MeasurementTable> tables,
        Dictionary<OutputRef, Mat> fullResolution)
    {
        Stats = stats;
        Elapsed = elapsed;
        _outcomes = outcomes;
        _durations = durations;
        _tables = tables;
        _thumbnails = thumbnails;
        _numbers = numbers;
        _fullResolution = fullResolution;
    }

    public EvaluationStats Stats { get; }

    /// <summary>Wall-clock time of the graph evaluation itself (without thumbnails and copies).</summary>
    public TimeSpan Elapsed { get; }

    /// <summary>How long the node took when it was last computed; null if it did not run (see EvaluationCache.GetDuration).</summary>
    /// <summary>
    /// The profile of this run: one entry per node of the (expanded) graph, in the order they ran - nodes
    /// computed now and nodes whose cached result was reused.
    /// </summary>
    public IReadOnlyList<NodeTiming> Timings { get; init; } = [];

    /// <summary>Bytes of image data the evaluation cache holds after this run (native memory).</summary>
    public long CacheBytes { get; init; }

    /// <summary>How many nodes were allowed to compute at the same time in this run (1 = one after another).</summary>
    public int MaxParallelism { get; init; } = 1;

    /// <summary>How many threads OpenCV may use INSIDE one node (cv::getNumThreads).</summary>
    public int OpenCvThreads { get; init; }

    /// <summary>Outputs of groups -> the real outputs behind them (GraphSnapshot.OutputAliases).</summary>
    internal IReadOnlyDictionary<OutputRef, OutputRef> Aliases { get; init; } = new Dictionary<OutputRef, OutputRef>();

    /// <summary>Expanded groups -> all real nodes inside them (GraphSnapshot.GroupMembers).</summary>
    internal IReadOnlyDictionary<Guid, IReadOnlyList<Guid>> GroupMembers { get; init; } = new Dictionary<Guid, IReadOnlyList<Guid>>();

    // Every getter below accepts a group's output too and answers for the real output behind it.
    private OutputRef Real(OutputRef output) => Aliases.GetValueOrDefault(output, output);

    /// <summary>For a group: the time of all nodes inside it together.</summary>
    public TimeSpan? GetDuration(Guid nodeId)
    {
        if (GroupMembers.TryGetValue(nodeId, out IReadOnlyList<Guid>? members))
        {
            List<TimeSpan> times = members.Where(_durations.ContainsKey).Select(id => _durations[id]).ToList();
            return times.Count == 0 ? null : times.Aggregate(TimeSpan.Zero, (sum, t) => sum + t);
        }
        return _durations.TryGetValue(nodeId, out TimeSpan duration) ? duration : null;
    }

    /// <summary>
    /// Full-resolution copy of a requested output, still OWNED by the report (valid until it is disposed).
    /// Null if the output was not requested, did not produce an image, or was already taken.
    /// </summary>
    public Mat? GetFullResolution(OutputRef output)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _fullResolution.GetValueOrDefault(Real(output));
    }

    /// <summary>
    /// Moves a full-resolution image OUT of the report: from now on the caller owns it (and disposes it),
    /// and the report no longer does. Returns null if there is none or it was already taken.
    /// </summary>
    /// <remarks>
    /// The editor keeps the previewed image after the report is gone - to read pixel values under the
    /// mouse. Taking it avoids one more full-size copy (Clone) per evaluation.
    /// </remarks>
    public Mat? TakeFullResolution(OutputRef output)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        // Remove(key, out value): take it out of the dictionary and get it in one step.
        return _fullResolution.Remove(Real(output), out Mat? image) ? image : null;
    }

    public NodeOutcome? GetOutcome(Guid nodeId) =>
        GroupMembers.TryGetValue(nodeId, out IReadOnlyList<Guid>? members) ? GroupOutcome(members) : _outcomes.GetValueOrDefault(nodeId);

    /// <summary>
    /// A group as a whole: failed if anything inside failed, skipped if something inside could not run, else
    /// succeeded (bypassed nodes inside do not count against it). The message is the first problem's.
    /// </summary>
    private NodeOutcome? GroupOutcome(IReadOnlyList<Guid> members)
    {
        List<NodeOutcome> outcomes = members.Select(id => _outcomes.GetValueOrDefault(id)).OfType<NodeOutcome>().ToList();
        if (outcomes.Count == 0)
        {
            return null;
        }
        foreach (NodeStatus status in new[] { NodeStatus.Failed, NodeStatus.Skipped })
        {
            if (outcomes.FirstOrDefault(o => o.Status == status) is { } problem)
            {
                return new NodeOutcome(status, $"Inside the group: {problem.Message}");
            }
        }
        return new NodeOutcome(NodeStatus.Succeeded, null);
    }

    public Mat? GetThumbnail(Guid nodeId, string portId)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _thumbnails.GetValueOrDefault(Real(new OutputRef(nodeId, portId)));
    }

    public double? GetNumber(Guid nodeId, string portId) =>
        _numbers.TryGetValue(Real(new OutputRef(nodeId, portId)), out double value) ? value : null;

    /// <summary>
    /// A table output. Not a copy - and it does not need to be: a MeasurementTable cannot change, so
    /// sharing it with the cache and the background thread is safe (unlike a Mat).
    /// </summary>
    public MeasurementTable? GetTable(Guid nodeId, string portId) =>
        _tables.GetValueOrDefault(Real(new OutputRef(nodeId, portId)));

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        foreach (Mat image in _thumbnails.Values.Concat(_fullResolution.Values))
        {
            image.Dispose();
        }
        _fullResolution.Clear();
    }
}
