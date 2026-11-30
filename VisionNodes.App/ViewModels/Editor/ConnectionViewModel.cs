using VisionNodes.Core.Model;

namespace VisionNodes.App.ViewModels.Editor;

/// <summary>A wire on the canvas: the UI counterpart of a Core <see cref="Connection"/>.</summary>
/// <remarks>
/// Holds the two connector ViewModels (whose anchors give the wire's end points) and the Core
/// record it represents, so removing a wire in the UI can remove exactly that connection from the graph.
/// Immutable: a wire is never "re-pointed", it is replaced.
/// </remarks>
public sealed class ConnectionViewModel(ConnectorViewModel source, ConnectorViewModel target, Connection model)
{
    /// <summary>The output connector the wire starts at.</summary>
    public ConnectorViewModel Source { get; } = source;

    /// <summary>The input connector the wire ends at.</summary>
    public ConnectorViewModel Target { get; } = target;

    public Connection Model { get; } = model;
}
