namespace VisionNodes.Core.Model;

/// <summary>
/// Computes the CURRENT type of an output - the declared type, or for an output that follows an input,
/// the type that the connections make it. Shared by <see cref="Graph"/> and <see cref="GraphSnapshot"/>.
/// </summary>
internal static class OutputTypes
{
    /// <param name="findNode">Node by id.</param>
    /// <param name="feeding">The connection feeding input (node id, port id), or null if unconnected.</param>
    public static PortType Resolve(Func<Guid, Node> findNode, Func<Guid, string, Connection?> feeding,
        Guid nodeId, string outputPortId)
    {
        Node node = findNode(nodeId);
        PortDefinition output = node.FindOutput(outputPortId)
            ?? throw new ArgumentException($"Node '{node.GetType().Name}' has no output '{outputPortId}'.");

        if (output.TypeSource is null)
        {
            return output.Type; // fixed type
        }

        Connection? source = feeding(nodeId, output.TypeSource);

        // Unconnected input: OPTIMISTIC - assume the most specific type the output can have. That makes
        // disconnecting and deleting always safe: types can only get narrower, and a narrower type fits
        // everywhere the wider one fitted. Only connecting can widen a type, and Graph.Connect checks that.
        if (source is null)
        {
            return output.Type;
        }

        // Follow the wire upstream. Recursion is fine here: the graph has no cycles (Graph guarantees
        // it) and image pipelines are short chains, so the depth stays small.
        PortType incoming = Resolve(findNode, feeding, source.SourceNodeId, source.SourcePortId);
        return incoming.Widen(output.Type);
    }
}
