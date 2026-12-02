using VisionNodes.Core.Groups;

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
        Guid nodeId, string outputPortId, Func<string, PortType>? groupInputs = null)
    {
        Node node = findNode(nodeId);
        PortDefinition output = node.FindOutput(outputPortId)
            ?? throw new ArgumentException($"Node '{node.GetType().Name}' has no output '{outputPortId}'.");

        if (node.IsBypassed)
        {
            return ResolveBypassed(findNode, feeding, node, output, groupInputs);
        }

        switch (node)
        {
            // Inside a group: what arrives at the group's input. Known only when the group is resolved from
            // OUTSIDE (groupInputs given); inside the group alone the declared type - the widest the input
            // accepts - is all we know, so inner wires are checked against that (see GroupInputNode).
            case GroupInputNode:
                return groupInputs?.Invoke(outputPortId) ?? output.Type;

            // A group: follow the wire into its output connection point INSIDE, with the types of the wires
            // that enter the group from outside. The group is therefore exactly as precise as its content.
            case GroupNode group:
                return group.ResolveOutput(outputPortId, inputId =>
                {
                    Connection? wire = feeding(nodeId, inputId);
                    return wire is null
                        ? Optimistic(group.FindInput(inputId)!.Type)
                        : Resolve(findNode, feeding, wire.SourceNodeId, wire.SourcePortId, groupInputs);
                });
        }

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
            PortType incoming = Resolve(findNode, feeding, source.SourceNodeId, source.SourcePortId, groupInputs);

            // Several followed inputs (A + B): the most general of all of them wins.
            result = result.Widen(incoming);
        }
        return result;
    }

    /// <summary>
    /// A bypassed node's output carries what arrives at its pass-through input, unchanged - so its type is the
    /// type coming from upstream, not the node's declared one (a bypassed Grayscale passes colour on).
    /// </summary>
    private static PortType ResolveBypassed(Func<Guid, Node> findNode, Func<Guid, string, Connection?> feeding,
        Node node, PortDefinition output, Func<string, PortType>? groupInputs)
    {
        PortDefinition? input = node.GetBypassInput(output);
        if (input is null)
        {
            // Nothing ever comes out of this output; the declared type keeps every wire on it valid.
            return output.Type;
        }
        Connection? source = feeding(node.Id, input.Id);
        if (source is null)
        {
            // Unconnected: nothing comes out yet. OPTIMISTIC as above - the most specific type the input can
            // carry, so that connecting it later can only WIDEN the type (and Graph.Connect checks widening).
            return Optimistic(input.Type);
        }
        return Resolve(findNode, feeding, source.SourceNodeId, source.SourcePortId, groupInputs);
    }

    /// <summary>
    /// What an UNCONNECTED input of this type contributes: the most specific type it can carry (see above), so
    /// that connecting it later can only widen types - and widening is what Graph.Connect checks.
    /// </summary>
    public static PortType Optimistic(PortType inputType) => inputType.IsImageChain() ? PortType.BinaryMask : inputType;
}
