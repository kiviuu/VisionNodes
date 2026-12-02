using VisionNodes.Core.Model;

namespace VisionNodes.Core.Groups;

/// <summary>
/// Collapsing nodes into a group and expanding a group back. Both keep the pipeline doing EXACTLY the same:
/// every wire that crossed the border of the selection now goes through a connection point of the group.
/// </summary>
public static class Grouping
{
    /// <summary>
    /// Moves <paramref name="nodeIds"/> into a new group, which takes their place in <paramref name="graph"/>.
    /// The positions of the moved nodes stay meaningful INSIDE the group (same ids, same coordinates).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Group inputs: one per OUTSIDE output that feeds the selection (one image used by three inner nodes is
    /// one input, not three). Group outputs: one per INSIDE output used outside.
    /// </para>
    /// <para>
    /// Declared types: an input gets the WIDEST image type its content accepts - a group made of a blur
    /// accepts colour even if it was cut out of a gray pipeline, a group starting with Otsu stays gray only.
    /// An output declares the type it has with the narrowest possible inputs (like a normal node's output that
    /// follows its input); its real type is always resolved through the content.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentException">Nothing to group, an unknown id, or a group connection point.</exception>
    public static GroupNode Group(Graph graph, IReadOnlyCollection<Guid> nodeIds, string name = "Group")
    {
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentNullException.ThrowIfNull(nodeIds);
        var selected = nodeIds.ToHashSet();
        if (selected.Count == 0)
        {
            throw new ArgumentException("Select at least one node to group.", nameof(nodeIds));
        }
        foreach (Guid id in selected)
        {
            if (graph.FindNode(id) is null or GroupInputNode or GroupOutputNode)
            {
                throw new ArgumentException($"Node '{id}' cannot be grouped (unknown, or a group connection point).", nameof(nodeIds));
            }
        }

        // 1. The border: which wires cross it, in which direction. Read BEFORE anything moves.
        List<Connection> wires = graph.Connections.ToList();
        List<Connection> internalWires = wires.Where(w => selected.Contains(w.SourceNodeId) && selected.Contains(w.TargetNodeId)).ToList();
        List<BorderPort> inputs = wires
            .Where(w => !selected.Contains(w.SourceNodeId) && selected.Contains(w.TargetNodeId))
            .GroupBy(w => (w.SourceNodeId, w.SourcePortId))
            .Select((g, index) => new BorderPort($"in{index + 1}",
                graph.FindNode(g.First().TargetNodeId)!.FindInput(g.First().TargetPortId)!.DisplayName,
                graph.GetOutputType(g.Key.SourceNodeId, g.Key.SourcePortId), g.Key.SourceNodeId, g.Key.SourcePortId, g.ToList()))
            .ToList();
        List<BorderPort> outputs = wires
            .Where(w => selected.Contains(w.SourceNodeId) && !selected.Contains(w.TargetNodeId))
            .GroupBy(w => (w.SourceNodeId, w.SourcePortId))
            .Select((g, index) => new BorderPort($"out{index + 1}",
                graph.FindNode(g.Key.SourceNodeId)!.FindOutput(g.Key.SourcePortId)!.DisplayName,
                graph.GetOutputType(g.Key.SourceNodeId, g.Key.SourcePortId), g.Key.SourceNodeId, g.Key.SourcePortId, g.ToList()))
            .ToList();
        MakeNamesUnique(inputs);
        MakeNamesUnique(outputs);

        // 2. The content: the nodes move (same instances, same ids), with their wires, between two connection
        // points. The input point starts with the types that arrive NOW, so every inner wire is valid.
        var inputNode = new GroupInputNode();
        inputNode.Build(inputs.Select(p => new GroupPort(p.Id, p.Name, p.Type)));
        var outputNode = new GroupOutputNode();
        outputNode.Build(outputs.Select(p => new GroupPort(p.Id, p.Name, p.Type)));

        var inner = new Graph();
        inner.AddNode(inputNode);
        foreach (Node node in graph.Nodes.Where(n => selected.Contains(n.Id)).ToList()) // graph order = saved order
        {
            graph.RemoveNode(node.Id);
            inner.AddNode(node);
        }
        inner.AddNode(outputNode);

        foreach (Connection w in internalWires)
        {
            Must(inner.Connect(w.SourceNodeId, w.SourcePortId, w.TargetNodeId, w.TargetPortId));
        }
        foreach (BorderPort input in inputs)
        {
            foreach (Connection w in input.Wires)
            {
                Must(inner.Connect(inputNode.Id, input.Id, w.TargetNodeId, w.TargetPortId));
            }
        }
        foreach (BorderPort output in outputs)
        {
            Must(inner.Connect(output.SourceNodeId, output.SourcePortId, outputNode.Id, output.Id));
        }

        // 3. Widen every image input as far as the content allows. One input at a time is enough: a wire's type
        // is the WIDEST of what reaches it, so inputs that are fine alone are fine together too.
        var declared = inputs.ToDictionary(p => p.Id, p => p.Type);
        foreach (BorderPort input in inputs.Where(p => p.Type.IsImageChain()))
        {
            foreach (PortType wider in new[] { PortType.Image, PortType.GrayImage }.Where(t => input.Type.CanConnectTo(t) && t != input.Type))
            {
                if (inner.FindInvalidWire(id => id == input.Id ? wider : declared[id]) is null)
                {
                    declared[input.Id] = wider;
                    inputNode.SetPortType(input.Id, wider);
                    break; // the list goes from the widest down
                }
            }
        }

        // 4. The outputs' declared types: with the narrowest possible inputs.
        PortType Narrowest(string inputId) => OutputTypes.Optimistic(declared[inputId]);
        List<GroupPort> outputPorts = outputs
            .Select(p => new GroupPort(p.Id, p.Name, inner.GetOutputType(p.SourceNodeId, p.SourcePortId, Narrowest)))
            .ToList();

        var group = new GroupNode { Name = name };
        group.Build(inner, inputNode, outputNode, outputPorts);

        // 5. The group takes the nodes' place: the outside wires now end / start at the group.
        graph.AddNode(group);
        foreach (BorderPort input in inputs)
        {
            Must(graph.Connect(input.SourceNodeId, input.SourcePortId, group.Id, input.Id));
        }
        foreach (BorderPort output in outputs)
        {
            foreach (Connection w in output.Wires)
            {
                Must(graph.Connect(group.Id, output.Id, w.TargetNodeId, w.TargetPortId));
            }
        }
        return group;
    }

    /// <summary>
    /// Puts the content of a group back into <paramref name="graph"/> in its place and rewires it the way the
    /// group was wired. Exposed parameters disappear with the group (they are the inner nodes' own anyway).
    /// </summary>
    /// <param name="moved">The nodes that came out of the group (not its connection points).</param>
    /// <param name="problem">Why nothing happened, when the result is false.</param>
    /// <returns>False only for a bypassed group whose bypass cannot be turned off (it would break a wire).</returns>
    public static bool TryUngroup(Graph graph, Guid groupId, out IReadOnlyList<Node> moved, out string? problem)
    {
        ArgumentNullException.ThrowIfNull(graph);
        var group = graph.FindNode(groupId) as GroupNode
            ?? throw new ArgumentException($"Node '{groupId}' is not a group of this graph.", nameof(groupId));
        moved = [];

        // A bypassed group passes its input on; expanded, its content would compute instead - turn the bypass off
        // first, with the usual check that nothing outside breaks.
        if (!graph.TrySetBypassed(groupId, false, out problem))
        {
            return false;
        }

        Graph inner = group.Inner;
        Guid inputPoint = group.InputNode.Id, outputPoint = group.OutputNode.Id;
        Dictionary<string, Connection?> enteringWires = group.Inputs.ToDictionary(p => p.Id, p => graph.GetInputConnection(groupId, p.Id));
        List<Connection> leavingWires = graph.Connections.Where(c => c.SourceNodeId == groupId).ToList();
        List<Connection> innerWires = inner.Connections.ToList();

        graph.RemoveNode(groupId);
        var nodes = inner.Nodes.Where(n => n is not (GroupInputNode or GroupOutputNode)).ToList();
        foreach (Node node in nodes)
        {
            inner.RemoveNode(node.Id);
            graph.AddNode(node);
        }

        // Where an inner wire's data really comes from: through the input point, from the wire that entered
        // the group there (null: that group input was not connected - the inner input stays empty).
        (Guid NodeId, string PortId)? RealSource(Connection w) =>
            w.SourceNodeId != inputPoint ? (w.SourceNodeId, w.SourcePortId)
            : enteringWires.GetValueOrDefault(w.SourcePortId) is { } entering ? (entering.SourceNodeId, entering.SourcePortId)
            : null;

        // Every wire set here was valid in the group (with the same or a narrower type), and a subset of valid
        // wires is valid too - so the order does not matter and nothing can fail.
        foreach (Connection w in innerWires.Where(w => w.TargetNodeId != outputPoint))
        {
            if (RealSource(w) is { } source)
            {
                Must(graph.Connect(source.NodeId, source.PortId, w.TargetNodeId, w.TargetPortId));
            }
        }
        foreach (Connection w in leavingWires)
        {
            Connection? feeding = innerWires.FirstOrDefault(i => i.TargetNodeId == outputPoint && i.TargetPortId == w.SourcePortId);
            if (feeding is not null && RealSource(feeding) is { } source)
            {
                Must(graph.Connect(source.NodeId, source.PortId, w.TargetNodeId, w.TargetPortId));
            }
        }

        moved = nodes;
        return true;
    }

    // "Image", "Image" -> "Image", "Image 2": the names label the connectors, two equal ones would be confusing.
    private static void MakeNamesUnique(List<BorderPort> ports)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < ports.Count; i++)
        {
            string name = ports[i].Name;
            for (int n = 2; !used.Add(name); n++)
            {
                name = $"{ports[i].Name} {n}";
            }
            ports[i] = ports[i] with { Name = name };
        }
    }

    // Rewiring the same, already valid wires cannot fail; if it does, that is a bug - stop loudly.
    private static void Must(ConnectResult result)
    {
        if (!result.IsSuccess)
        {
            throw new InvalidOperationException($"Regrouping could not restore a wire: {result.Message}");
        }
    }

    /// <summary>A wire crossing the border of the selection, collected per OUTPUT it starts from.</summary>
    private sealed record BorderPort(string Id, string Name, PortType Type, Guid SourceNodeId, string SourcePortId,
        List<Connection> Wires);
}
