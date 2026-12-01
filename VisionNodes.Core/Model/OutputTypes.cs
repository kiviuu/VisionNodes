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

        // Fixed output: the loop does not run and the declared type is the answer.
        PortType result = output.Type;
        foreach (string inputId in output.TypeSources)
        {
            Connection? source = feeding(nodeId, inputId);

            // Unconnected input: OPTIMISTIC - it adds nothing, as if the most specific type arrived. That
            // makes disconnecting and deleting always safe: types can only get narrower, and a narrower type
            // fits everywhere the wider one fitted. Only connecting can widen a type, and Graph.Connect checks that.
            if (source is null)
            {
                continue;
            }

            // Follow the wire upstream. Recursion is fine here: the graph has no cycles (Graph guarantees
            // it) and image pipelines are short chains, so the depth stays small.
            PortType incoming = Resolve(findNode, feeding, source.SourceNodeId, source.SourcePortId);

            // Several followed inputs (A + B): the most general of all of them wins.
            result = result.Widen(incoming);
        }
        return result;
    }
}
