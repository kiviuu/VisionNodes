namespace VisionNodes.Core.Serialization;

/// <summary>
/// Operations on parts of a <see cref="GraphDocument"/>: the basis of copy / cut / paste / duplicate.
/// </summary>
/// <remarks>
/// Copying works on DOCUMENTS (data), not on live nodes: a copy is a serialized snapshot, so later
/// edits of the original nodes do not change what is in the clipboard, and pasting simply goes
/// through the normal loading code (GraphSerializer.FromDocument) with all its validation.
/// </remarks>
public static class GraphFragments
{
    /// <summary>
    /// The given nodes and the connections BETWEEN them. Connections to nodes outside the selection
    /// are dropped (pasting a blur node alone gives an unconnected blur node).
    /// </summary>
    public static GraphDocument Extract(GraphDocument source, IReadOnlySet<Guid> nodeIds)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(nodeIds);

        return new GraphDocument
        {
            Nodes = source.Nodes.Where(n => nodeIds.Contains(n.Id)).ToList(),
            Connections = source.Connections
                .Where(c => nodeIds.Contains(c.SourceNodeId) && nodeIds.Contains(c.TargetNodeId))
                .ToList()
        };
    }

    /// <summary>
    /// A copy of <paramref name="fragment"/> with NEW node ids (connections re-pointed accordingly) and
    /// positions shifted by (<paramref name="dx"/>, <paramref name="dy"/>).
    /// </summary>
    /// <remarks>
    /// New ids are essential: the same fragment can be pasted many times into one graph, and the graph
    /// rejects duplicate ids. The old -> new map keeps the connections inside the fragment intact.
    /// Node states (parameters) are JsonElements - immutable values - so they can be shared as they are.
    /// </remarks>
    public static GraphDocument WithNewIds(GraphDocument fragment, double dx, double dy)
    {
        ArgumentNullException.ThrowIfNull(fragment);

        Dictionary<Guid, Guid> newIds = fragment.Nodes.ToDictionary(n => n.Id, _ => Guid.NewGuid());

        return new GraphDocument
        {
            Nodes = fragment.Nodes.Select(n => new NodeDocument
            {
                Id = newIds[n.Id],
                TypeId = n.TypeId,
                X = n.X + dx,
                Y = n.Y + dy,
                State = n.State
            }).ToList(),
            Connections = fragment.Connections.Select(c => new ConnectionDocument
            {
                SourceNodeId = newIds[c.SourceNodeId],
                SourcePortId = c.SourcePortId,
                TargetNodeId = newIds[c.TargetNodeId],
                TargetPortId = c.TargetPortId
            }).ToList()
        };
    }

    /// <summary>Top-left corner of the fragment's nodes: the reference point for placing a paste.</summary>
    public static (double X, double Y) TopLeft(GraphDocument fragment) =>
        fragment.Nodes.Count == 0 ? (0, 0) : (fragment.Nodes.Min(n => n.X), fragment.Nodes.Min(n => n.Y));
}
