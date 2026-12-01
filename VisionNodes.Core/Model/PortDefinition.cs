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
/// Kind of data, used for connection validation. For an output with <paramref name="TypeSource"/> this is
/// the MOST SPECIFIC type the output can have (see below).
/// </param>
/// <param name="TypeSource">
/// Outputs only. When set, the output's type FOLLOWS the input with this id:
/// <c>actual type = Widen(type arriving at that input, Type)</c>. Example: Gaussian blur's output follows
/// its input with Type = GrayImage, so gray in -> gray out, colour in -> colour out, mask in -> gray out.
/// Null = fixed type. The current type of such an output is known only inside a graph
/// (<see cref="Graph.GetOutputType"/>), because it depends on the connections.
/// </param>
/// <remarks>
/// Values computed during evaluation live in a separate execution context, not here.
/// Thanks to that, one graph definition can be evaluated on many images at the same
/// time (batch mode) without the runs overwriting each other's results.
/// </remarks>
public sealed record PortDefinition(string Id, string DisplayName, PortType Type, string? TypeSource = null);
