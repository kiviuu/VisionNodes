namespace VisionNodes.Core.Model;

/// <summary>
/// Base class for every operation in the graph (load image, blur, threshold, ...).
/// </summary>
/// <remarks>
/// <para>
/// Unlike SmartExchanger's <c>BaseNodeViewModel</c>, this class knows nothing about the UI:
/// no <c>INotifyPropertyChanged</c>, no position on the canvas, no title. The App project
/// wraps a node in a NodeViewModel that adds those things. That separation is what lets
/// the same node run inside the CLI / batch pipeline.
/// </para>
/// <para>
/// Ports are declared once, in the derived class constructor, and never change afterwards.
/// A node's "shape" is therefore immutable, which makes it safe to read from many threads.
/// </para>
/// </remarks>
public abstract class Node
{
    // Private mutable lists + public read-only views: derived classes add ports only
    // through AddInput/AddOutput (which validate), outside code can only read them.
    private readonly List<PortDefinition> _inputs = new();
    private readonly List<PortDefinition> _outputs = new();

    /// <summary>
    /// Identity of the node inside a graph and in project files.
    /// <c>internal set</c>: only Core (the project loader) may restore a saved id.
    /// </summary>
    public Guid Id { get; internal set; } = Guid.NewGuid();

    public IReadOnlyList<PortDefinition> Inputs => _inputs;

    public IReadOnlyList<PortDefinition> Outputs => _outputs;

    /// <summary>Finds an input port by its id, or returns null.</summary>
    public PortDefinition? FindInput(string portId) => Find(_inputs, portId);

    /// <summary>Finds an output port by its id, or returns null.</summary>
    public PortDefinition? FindOutput(string portId) => Find(_outputs, portId);

    /// <summary>Declares an input port. Call from the derived class constructor.</summary>
    protected PortDefinition AddInput(string id, string displayName, PortType type) =>
        Add(_inputs, id, displayName, type, "input");

    /// <summary>Declares an output port. Call from the derived class constructor.</summary>
    protected PortDefinition AddOutput(string id, string displayName, PortType type) =>
        Add(_outputs, id, displayName, type, "output");

    private PortDefinition Add(List<PortDefinition> ports, string id, string displayName, PortType type, string kind)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);

        // Enum values are just ints: (PortType)42 compiles fine, so check it explicitly.
        if (!Enum.IsDefined(type))
        {
            throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown port type.");
        }

        // Duplicate ids would make saved connections ambiguous. This is a programming
        // error in the node class, so fail fast with an exception (not a validation result).
        if (Find(ports, id) is not null)
        {
            throw new InvalidOperationException(
                $"Node '{GetType().Name}' already declares an {kind} port with id '{id}'.");
        }

        var port = new PortDefinition(id, displayName, type);
        ports.Add(port);
        return port;
    }

    private static PortDefinition? Find(List<PortDefinition> ports, string portId)
    {
        // Linear search on purpose: a node has 1-4 ports, a Dictionary would be slower
        // and would lose declaration order (which the UI uses to lay out ports).
        foreach (PortDefinition port in ports)
        {
            if (string.Equals(port.Id, portId, StringComparison.Ordinal))
            {
                return port;
            }
        }
        return null;
    }
}
