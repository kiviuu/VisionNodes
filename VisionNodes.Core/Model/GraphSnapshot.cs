using VisionNodes.Core.Evaluation;

namespace VisionNodes.Core.Model;

/// <summary>
/// Immutable copy of a <see cref="Graph"/> at one moment: what the evaluator actually runs.
/// </summary>
/// <remarks>
/// <para>
/// The editor keeps changing the live graph on the UI thread. If a background evaluation
/// read that graph directly, it could see half of a change (a connection removed, its
/// replacement not yet added) or a parameter changing between two lines of a node.
/// A snapshot removes the problem instead of guarding it with locks: nobody can modify it,
/// so any number of threads may read it at the same time.
/// </para>
/// <para>
/// Nodes are copies (<see cref="Node.CreateSnapshot"/>) with the same ids, so results
/// computed from the snapshot map 1:1 onto the nodes of the live graph.
/// </para>
/// </remarks>
public sealed class GraphSnapshot
{
    // Immutability makes an index cheap and safe: unlike in Graph, it can never go out of sync.
    private readonly Dictionary<(Guid NodeId, string PortId), Connection> _connectionByInput;

    internal GraphSnapshot(IReadOnlyList<Node> nodes, IReadOnlyList<Connection> connections,
        IReadOnlyDictionary<OutputRef, OutputRef>? outputAliases = null,
        IReadOnlyDictionary<Guid, IReadOnlyList<Guid>>? groupMembers = null)
    {
        Nodes = nodes;
        Connections = connections;
        _connectionByInput = connections.ToDictionary(c => (c.TargetNodeId, c.TargetPortId));
        OutputAliases = outputAliases ?? new Dictionary<OutputRef, OutputRef>();
        GroupMembers = groupMembers ?? new Dictionary<Guid, IReadOnlyList<Guid>>();
    }

    /// <summary>
    /// Outputs of expanded groups (and of their input connection points), each with the real output whose
    /// data it carries. The editor asks for "the group's output"; the evaluator only knows the real one.
    /// </summary>
    public IReadOnlyDictionary<OutputRef, OutputRef> OutputAliases { get; }

    /// <summary>Every expanded group with ALL the real nodes inside it (nested groups included).</summary>
    public IReadOnlyDictionary<Guid, IReadOnlyList<Guid>> GroupMembers { get; }

    /// <summary>The real output behind <paramref name="output"/> (itself when it is not a group's).</summary>
    public OutputRef ResolveAlias(OutputRef output) => OutputAliases.GetValueOrDefault(output, output);

    public IReadOnlyList<Node> Nodes { get; }

    public IReadOnlyList<Connection> Connections { get; }

    public Connection? GetInputConnection(Guid nodeId, string inputPortId) =>
        _connectionByInput.GetValueOrDefault((nodeId, inputPortId));

    /// <summary>Current type of an output in this snapshot (see <see cref="Graph.GetOutputType"/>).</summary>
    public PortType GetOutputType(Guid nodeId, string outputPortId) =>
        OutputTypes.Resolve(id => Nodes.First(n => n.Id == id), GetInputConnection, nodeId, outputPortId);

    /// <summary>
    /// A new snapshot with some nodes replaced by the given copies (same ids). A caller that keeps its copies and
    /// passes the SAME copy again gets the same Version again - and so the cache's result of it (a parameter sweep:
    /// one copy per value, reused for every setting with that value).
    /// </summary>
    internal GraphSnapshot WithNodes(IReadOnlyDictionary<Guid, Node> replacements) =>
        new(Nodes.Select(node => replacements.GetValueOrDefault(node.Id, node)).ToList(), Connections, OutputAliases, GroupMembers);

    /// <summary>
    /// A new snapshot in which ONE node is a fresh copy changed by <paramref name="change"/>; all other
    /// nodes are shared with this snapshot. The batch runner uses it to give every image its own source
    /// node ("process THIS file") without copying the whole graph.
    /// </summary>
    /// <remarks>
    /// Sharing is safe because snapshot nodes are never modified: evaluation only READS parameters
    /// (the Node.Evaluate contract), so any number of threads may use the same node copy at once.
    /// The changed copy gets a new Version (SetParameter), so a cache that saw the previous file
    /// recomputes this node and everything downstream - and still reuses independent branches.
    /// </remarks>
    internal GraphSnapshot WithChangedNode<TNode>(Guid nodeId, Action<TNode> change) where TNode : Node
    {
        var nodes = Nodes
            .Select(node =>
            {
                if (node.Id != nodeId)
                {
                    return node;
                }
                var copy = (TNode)node.CreateSnapshot();
                change(copy);
                return copy;
            })
            .ToList();
        return new GraphSnapshot(nodes, Connections, OutputAliases, GroupMembers);
    }
}
