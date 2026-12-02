using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.Utility;

namespace VisionNodes.Core.Groups;

/// <summary>
/// Turns a graph with groups into ONE flat snapshot for the evaluator: every group (that is not bypassed) is
/// replaced by its content, and the wires go straight through the connection points.
/// </summary>
/// <remarks>
/// <para>
/// Why flatten instead of evaluating a group as a sub-evaluation: the cache, the thumbnails, the cancellation
/// and the batch runner all work per node. Flattened, a node inside a group is just a node - its result is
/// cached on its own, a parameter changed inside recomputes only what comes after it, and nothing in the
/// evaluator had to change. The ids stay the same, so the editor finds every inner node's result.
/// </para>
/// <para>
/// Example: <c>Load -> [Group: in -> Blur -> Otsu -> out] -> Output</c> becomes
/// <c>Load -> Blur -> Otsu -> Output</c>, plus the alias "group's output = Otsu's output".
/// </para>
/// </remarks>
internal static class GraphFlattener
{
    public static GraphSnapshot Flatten(Graph root)
    {
        var nodes = new List<Node>();
        var connections = new List<Connection>();
        var aliases = new Dictionary<OutputRef, OutputRef>();
        var members = new Dictionary<Guid, IReadOnlyList<Guid>>();

        Visit(new Scope(root, Owner: null, Parent: null));
        return new GraphSnapshot(nodes, connections, aliases, members);

        // Adds the real nodes of one graph level (and, recursively, of the groups in it); returns their ids.
        List<Guid> Visit(Scope scope)
        {
            var added = new List<Guid>();
            foreach (Node node in scope.Graph.Nodes)
            {
                switch (node)
                {
                    case GroupNode { IsBypassed: false } group:
                        List<Guid> inside = Visit(new Scope(group.Inner, group, scope));
                        members[group.Id] = inside;
                        added.AddRange(inside);
                        AddAliases(scope, group);
                        break;
                    case GroupInputNode input:
                        AddAliases(scope, input); // inside a group the editor shows what enters it
                        break;
                    case GroupOutputNode:
                        break; // only a connection point: its wires are followed from the outside
                    case RerouteNode reroute:
                        AddAliases(scope, reroute); // only a point on a wire: the wire goes straight through
                        break;
                    default:
                        nodes.Add(node.CreateSnapshot());
                        added.Add(node.Id);
                        break;
                }
            }

            foreach (Connection wire in scope.Graph.Connections)
            {
                // Wires INTO an expanded group or into the output connection point are not real: they are
                // followed (by SourceOf) from the inner node that reads them.
                Node target = scope.Graph.FindNode(wire.TargetNodeId)!;
                if (target is GroupOutputNode or RerouteNode or GroupNode { IsBypassed: false })
                {
                    continue;
                }
                if (SourceOf(scope, wire.SourceNodeId, wire.SourcePortId) is { } source)
                {
                    connections.Add(new Connection(source.NodeId, source.PortId, wire.TargetNodeId, wire.TargetPortId));
                }
                // null: the wire comes through a connection point that has nothing behind it - the input stays
                // unconnected, exactly as if the user had not wired it.
            }
            return added;
        }

        void AddAliases(Scope scope, Node node)
        {
            foreach (PortDefinition output in node.Outputs)
            {
                if (SourceOf(scope, node.Id, output.Id) is { } source)
                {
                    aliases[new OutputRef(node.Id, output.Id)] = source;
                }
            }
        }
    }

    /// <summary>
    /// The REAL output that the output <paramref name="portId"/> of node <paramref name="nodeId"/> (in
    /// <paramref name="scope"/>) carries: into a group through its output connection point, out of a group
    /// through its input connection point - as many levels as needed. Null when a connection point on the way
    /// has no wire.
    /// </summary>
    private static OutputRef? SourceOf(Scope scope, Guid nodeId, string portId)
    {
        while (true) // a loop instead of recursion: every step moves one wire upstream, and the graph has no cycles
        {
            Node node = scope.Graph.FindNode(nodeId)!;
            Connection? wire;
            switch (node)
            {
                case GroupNode { IsBypassed: false } group:
                    wire = group.Inner.GetInputConnection(group.OutputNode.Id, portId);
                    scope = new Scope(group.Inner, group, scope);
                    break;
                case GroupInputNode when scope is { Owner: { } owner, Parent: { } parent }:
                    wire = parent.Graph.GetInputConnection(owner.Id, portId);
                    scope = parent;
                    break;
                case GroupInputNode:
                    return null; // a connection point outside any group: nothing can arrive there
                case RerouteNode reroute:
                    wire = scope.Graph.GetInputConnection(reroute.Id, RerouteNode.InputPort); // the same level
                    break;
                default:
                    return new OutputRef(nodeId, portId);
            }
            if (wire is null)
            {
                return null;
            }
            nodeId = wire.SourceNodeId;
            portId = wire.SourcePortId;
        }
    }

    /// <summary>One graph level: the graph, the group it belongs to and the level around it (null for the main graph).</summary>
    private sealed record Scope(Graph Graph, GroupNode? Owner, Scope? Parent);
}
