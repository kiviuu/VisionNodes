namespace VisionNodes.Core.Model;

/// <summary>
/// Which port of a NEW (not yet connected) node a dragged wire should attach to - used when a wire is dropped
/// on empty canvas and the user picks a node to create there.
/// </summary>
/// <remarks>
/// Only TYPES are looked at here; the graph rules that depend on the rest of the graph (cycles, types further
/// down) are checked by <see cref="Graph.CanConnect"/> when the wire is really made. Ports whose type matches
/// EXACTLY come first: a mask dragged into "Apply mask" belongs to its Mask input, not to its Image input,
/// although the Image input would accept it too.
/// </remarks>
public static class PortMatching
{
    /// <summary>
    /// The inputs of <paramref name="node"/> that accept data of type <paramref name="outputType"/>, best first
    /// (exact type, then more general ones, each group in declaration order).
    /// </summary>
    public static IReadOnlyList<PortDefinition> InputsAccepting(Node node, PortType outputType)
    {
        ArgumentNullException.ThrowIfNull(node);
        return node.Inputs
            .Where(input => outputType.CanConnectTo(input.Type))
            .OrderBy(input => input.Type == outputType ? 0 : 1) // OrderBy is stable: declaration order stays
            .ToList();
    }

    /// <summary>
    /// The outputs of an UNCONNECTED <paramref name="node"/> that can feed an input of type
    /// <paramref name="inputType"/>, best first (exact type, then narrower ones).
    /// </summary>
    /// <remarks>
    /// With nothing connected, an output that follows its inputs has its declared type: unconnected inputs add
    /// nothing (see OutputTypes.Resolve). So the declared type is the right one for a node just created.
    /// </remarks>
    public static IReadOnlyList<PortDefinition> OutputsFeeding(Node node, PortType inputType)
    {
        ArgumentNullException.ThrowIfNull(node);
        return node.Outputs
            .Where(output => output.Type.CanConnectTo(inputType))
            .OrderBy(output => output.Type == inputType ? 0 : 1)
            .ToList();
    }
}
