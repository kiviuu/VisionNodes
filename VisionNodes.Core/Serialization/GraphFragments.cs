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
    /// The given nodes and the connections BETWEEN them, plus the given frames. Connections to nodes outside
    /// the selection are dropped (pasting a blur node alone gives an unconnected blur node).
    /// </summary>
    public static GraphDocument Extract(GraphDocument source, IReadOnlySet<Guid> nodeIds, IReadOnlySet<Guid>? frameIds = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(nodeIds);

        return new GraphDocument
        {
            Nodes = source.Nodes.Where(n => nodeIds.Contains(n.Id)).ToList(),
            Connections = source.Connections
                .Where(c => nodeIds.Contains(c.SourceNodeId) && nodeIds.Contains(c.TargetNodeId))
                .ToList(),
            Frames = source.Frames.Where(f => frameIds?.Contains(f.Id) == true).ToList()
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

        // New ids for EVERY node, the ones inside groups too: a pasted copy of a group must not share inner ids
        // with the original - an evaluation expands both into one flat graph, where ids must be unique.
        var newIds = new Dictionary<Guid, Guid>();
        CollectIds(fragment, newIds);
        return Renumber(fragment, newIds, dx, dy);
    }

    private static void CollectIds(GraphDocument document, Dictionary<Guid, Guid> newIds)
    {
        foreach (NodeDocument node in document.Nodes)
        {
            newIds[node.Id] = Guid.NewGuid();
            if (node.Group is { } group)
            {
                CollectIds(group.Graph, newIds);
            }
        }
    }

    // dx, dy only for the top level: a group's content has its own canvas, its positions stay as they are.
    private static GraphDocument Renumber(GraphDocument fragment, Dictionary<Guid, Guid> newIds, double dx, double dy)
    {
        return new GraphDocument
        {
            Nodes = fragment.Nodes.Select(n => new NodeDocument
            {
                Id = newIds[n.Id],
                TypeId = n.TypeId,
                X = n.X + dx,
                Y = n.Y + dy,
                Bypassed = n.Bypassed,
                Preview = n.Preview,
                State = n.State,
                Group = n.Group is { } group
                    ? new GroupDocument
                    {
                        Inputs = group.Inputs.ToList(),
                        Outputs = group.Outputs.ToList(),
                        InputNodeId = newIds[group.InputNodeId],
                        OutputNodeId = newIds[group.OutputNodeId],
                        Graph = Renumber(group.Graph, newIds, 0, 0),
                        Exposed = group.Exposed
                            .Where(e => newIds.ContainsKey(e.NodeId))
                            .Select(e => new ExposedParameterDocument { NodeId = newIds[e.NodeId], Parameter = e.Parameter })
                            .ToList()
                    }
                    : null
            }).ToList(),
            Connections = fragment.Connections.Select(c => new ConnectionDocument
            {
                SourceNodeId = newIds[c.SourceNodeId],
                SourcePortId = c.SourcePortId,
                TargetNodeId = newIds[c.TargetNodeId],
                TargetPortId = c.TargetPortId
            }).ToList(),
            // Frames are copied as they are, only with a new id and the same shift as the nodes.
            Frames = fragment.Frames.Select(f => new FrameDocument
            {
                Id = Guid.NewGuid(),
                Title = f.Title,
                Text = f.Text,
                Color = f.Color,
                X = f.X + dx,
                Y = f.Y + dy,
                Width = f.Width,
                Height = f.Height
            }).ToList()
        };
    }

    /// <summary>
    /// Top-left corner of everything in the fragment (nodes and frames): the reference point for placing
    /// a paste. With a frame, that is the frame's corner, so the pasted frame appears under the mouse.
    /// </summary>
    public static (double X, double Y) TopLeft(GraphDocument fragment)
    {
        var xs = fragment.Nodes.Select(n => n.X).Concat(fragment.Frames.Select(f => f.X)).ToList();
        var ys = fragment.Nodes.Select(n => n.Y).Concat(fragment.Frames.Select(f => f.Y)).ToList();
        return xs.Count == 0 ? (0, 0) : (xs.Min(), ys.Min());
    }
}
