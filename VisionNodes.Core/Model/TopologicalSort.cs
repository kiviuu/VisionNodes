namespace VisionNodes.Core.Model;

/// <summary>
/// Orders nodes so that every node comes after all nodes it depends on
/// (the order in which the evaluator must compute them).
/// </summary>
/// <remarks>
/// <para>
/// Uses Kahn's algorithm, grouped into LAYERS:
/// <code>
/// layer 0: nodes with no incoming connections (sources, e.g. "Load image")
/// layer 1: nodes whose inputs come only from layer 0
/// layer k: nodes whose inputs come from layers &lt; k (at least one from layer k-1)
/// </code>
/// Nodes inside one layer never depend on each other (a connection always goes
/// from a lower layer to a higher one), so they may be computed in parallel.
/// </para>
/// <para>
/// Static and working on plain lists (not on <see cref="Graph"/> internals), so it can
/// sort the live graph as well as an immutable snapshot or a graph being loaded from a file.
/// </para>
/// </remarks>
public static class TopologicalSort
{
    /// <summary>Returns nodes grouped into dependency layers.</summary>
    public static IReadOnlyList<IReadOnlyList<Node>> Layers(Graph graph)
    {
        ArgumentNullException.ThrowIfNull(graph);
        return Layers(graph.Nodes, graph.Connections);
    }

    /// <summary>Returns nodes as one flat list in a valid evaluation order.</summary>
    public static IReadOnlyList<Node> Order(Graph graph) =>
        Layers(graph).SelectMany(layer => layer).ToList();

    /// <summary>Returns nodes grouped into dependency layers.</summary>
    /// <exception cref="ArgumentException">A connection references a node missing from <paramref name="nodes"/>.</exception>
    /// <exception cref="InvalidOperationException">The connections contain a cycle.</exception>
    public static IReadOnlyList<IReadOnlyList<Node>> Layers(IReadOnlyList<Node> nodes, IReadOnlyList<Connection> connections)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        ArgumentNullException.ThrowIfNull(connections);

        // Position of each node in the input list. Used to sort every layer, so the result
        // is DETERMINISTIC: the same graph always gives the same order (stable tests,
        // reproducible logs, no "works on my machine" differences).
        var indexOf = new Dictionary<Guid, int>(nodes.Count);
        for (int i = 0; i < nodes.Count; i++)
        {
            indexOf.Add(nodes[i].Id, i);
        }

        // In-degree = number of incoming CONNECTIONS (not distinct source nodes).
        // A blend node fed twice by the same source has in-degree 2; that is fine because
        // we also decrement once per connection below.
        var inDegree = new int[nodes.Count];

        // Adjacency list: for each node index, the indexes of nodes its outputs feed.
        // Built once in O(E), so the main loop does not rescan all connections per node.
        var outgoing = new List<int>[nodes.Count];
        for (int i = 0; i < nodes.Count; i++)
        {
            outgoing[i] = new List<int>();
        }

        foreach (Connection connection in connections)
        {
            int source = IndexOf(indexOf, connection.SourceNodeId);
            int target = IndexOf(indexOf, connection.TargetNodeId);
            outgoing[source].Add(target);
            inDegree[target]++;
        }

        // Layer 0: everything nothing points to. Index order = input order.
        var current = new List<int>();
        for (int i = 0; i < nodes.Count; i++)
        {
            if (inDegree[i] == 0)
            {
                current.Add(i);
            }
        }

        var layers = new List<IReadOnlyList<Node>>();
        int processed = 0;

        while (current.Count > 0)
        {
            layers.Add(current.Select(i => nodes[i]).ToList());
            processed += current.Count;

            // "Remove" the current layer from the graph: every connection leaving it
            // lowers the in-degree of its target. A node whose in-degree drops to 0 has
            // all its inputs computed, so it belongs to the next layer.
            var next = new List<int>();
            foreach (int node in current)
            {
                foreach (int target in outgoing[node])
                {
                    inDegree[target]--;
                    if (inDegree[target] == 0)
                    {
                        next.Add(target);
                    }
                }
            }

            // Discovery order depends on which predecessor finished last; sorting by the
            // original index removes that randomness.
            next.Sort();
            current = next;
        }

        // Nodes on a cycle never reach in-degree 0, so they are never processed.
        // Graph prevents cycles, but this method also accepts raw lists (e.g. from a file).
        if (processed != nodes.Count)
        {
            throw new InvalidOperationException("The graph contains a cycle.");
        }

        return layers;
    }

    private static int IndexOf(Dictionary<Guid, int> indexOf, Guid nodeId) =>
        indexOf.TryGetValue(nodeId, out int index)
            ? index
            : throw new ArgumentException($"A connection references node '{nodeId}', which is not in the node list.");
}
