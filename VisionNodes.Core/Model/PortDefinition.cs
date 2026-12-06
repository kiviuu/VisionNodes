namespace VisionNodes.Core.Model;

/// <summary>
/// Describes a port: WHAT it accepts or produces. It never holds a value.
/// </summary>
/// <param name="Id">
/// Stable identifier used in project files (<c>ConnectionDocument.SourcePortId</c> / <c>TargetPortId</c>).
/// Never rename it once projects exist, or saved connections will break. Change <paramref name="DisplayName"/> instead.
/// </param>
/// <param name="DisplayName">Label shown in the editor; free to change and localize.</param>
/// <param name="Type">
/// Kind of data, used for connection validation. For an output with <see cref="TypeSources"/> this is
/// the MOST SPECIFIC type the output can have (see below).
/// </param>
/// <remarks>
/// Values computed during evaluation live in a separate execution context, not here.
/// Thanks to that, one graph definition can be evaluated on many images at the same
/// time (batch mode) without the runs overwriting each other's results.
/// </remarks>
public sealed record PortDefinition(string Id, string DisplayName, PortType Type)
{
    /// <summary>
    /// Outputs only. When not empty, the output's type FOLLOWS these inputs:
    /// <c>actual type = Widen(Type, type arriving at each listed input)</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// One input - Gaussian blur follows its input with Type = GrayImage: gray in -> gray out,
    /// colour in -> colour out, mask in -> gray out.
    /// </para>
    /// <para>
    /// Several inputs - "Arithmetic" (A + B) follows both: the result has the more general format of the
    /// two (gray + colour -> colour), because the narrower one is converted up before computing.
    /// </para>
    /// <para>
    /// Empty = fixed type. The current type of a following output is known only inside a graph
    /// (<see cref="Graph.GetOutputType"/>), because it depends on the connections.
    /// </para>
    /// <para>
    /// "init" = can be set only in an object initializer (<c>new PortDefinition(...) { TypeSources = ... }</c>),
    /// after that the port is immutable like the rest of the record.
    /// </para>
    /// </remarks>
    public IReadOnlyList<string> TypeSources { get; init; } = [];

    /// <summary>True when the type of this output depends on what is connected to some inputs.</summary>
    public bool FollowsInputs => TypeSources.Count > 0;

    /// <summary>
    /// Inputs: an optional input may stay unconnected: the node still runs and gets no value there
    /// (<see cref="Evaluation.NodeInputs.TryGetImage"/>). A CONNECTED optional input whose upstream node did not
    /// succeed still skips the node - "no data" and "broken data" are not the same.
    /// Outputs: an optional output may be left without a value - the node produces it only with some settings
    /// (Video's Moving objects needs Background on). A node connected there is skipped, with a message saying so.
    /// </summary>
    public bool Optional { get; init; }
}
