using VisionNodes.Core.Model;

namespace VisionNodes.Core.Groups;

/// <summary>Walking a live graph with its groups.</summary>
public static class GraphWalk
{
    /// <summary>Every node of <paramref name="graph"/> and, recursively, of the groups in it (the groups themselves too).</summary>
    public static IEnumerable<Node> AllNodes(Graph graph) =>
        graph.Nodes.SelectMany(node => node is GroupNode group ? AllNodes(group.Inner).Prepend(node) : [node]);
}
