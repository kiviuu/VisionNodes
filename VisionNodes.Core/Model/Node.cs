using VisionNodes.Core.Evaluation;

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

    /// <summary>
    /// Parameter revision: grows by one every time a parameter actually changes.
    /// The evaluation cache compares it with the revision it computed the node for,
    /// so nobody has to remember to "mark the node dirty" by hand.
    /// </summary>
    /// <remarks>
    /// Like the graph, parameters are changed only from the UI thread, so a plain
    /// increment is enough (no Interlocked needed).
    /// </remarks>
    public long Version { get; private set; }

    /// <summary>
    /// Forces recomputation of this node (and everything downstream) on the next evaluation,
    /// e.g. when the loaded image file was changed on disk by another program.
    /// </summary>
    public void Invalidate() => Version++;

    /// <summary>
    /// Setter helper for parameters. Usage in a derived class:
    /// <code>
    /// private double _sigma = 1.0;
    /// public double Sigma { get => _sigma; set => SetParameter(ref _sigma, value); }
    /// </code>
    /// Same idea as ObservableObject.SetProperty from CommunityToolkit.Mvvm, but instead of
    /// raising PropertyChanged (a UI concept) it bumps <see cref="Version"/>.
    /// </summary>
    /// <returns>True if the value changed.</returns>
    protected bool SetParameter<T>(ref T field, T value)
    {
        // Setting the same value again (e.g. a slider snapping back) must not trigger
        // a recomputation. EqualityComparer<T>.Default handles value types without boxing.
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }
        field = value;
        Version++;
        return true;
    }

    /// <summary>
    /// Copy of this node used by a <see cref="GraphSnapshot"/>: the background evaluation
    /// works on the copy while the UI keeps editing the original.
    /// </summary>
    /// <remarks>
    /// MemberwiseClone makes a SHALLOW copy: value-type fields and strings are effectively
    /// copied, reference-type fields are shared. That is safe here because port lists are
    /// never modified after the constructor. Parameters must therefore be values or immutable
    /// objects; a mutable array parameter (e.g. a custom kernel) would be shared between
    /// the UI and the background thread and would need a deep copy.
    /// </remarks>
    internal Node CreateSnapshot() => (Node)MemberwiseClone();

    public IReadOnlyList<PortDefinition> Inputs => _inputs;

    public IReadOnlyList<PortDefinition> Outputs => _outputs;

    /// <summary>Finds an input port by its id, or returns null.</summary>
    public PortDefinition? FindInput(string portId) => Find(_inputs, portId);

    /// <summary>Finds an output port by its id, or returns null.</summary>
    public PortDefinition? FindOutput(string portId) => Find(_outputs, portId);

    /// <summary>
    /// Computes the node's outputs from its inputs. Called by the evaluator only.
    /// </summary>
    /// <remarks>
    /// Contract (the same one SmartExchanger's Render had, adapted to Mat):
    /// <list type="bullet">
    /// <item>input Mats are borrowed: never Dispose, modify or output them (Clone if needed),</item>
    /// <item>every declared output must be set, preferably via <see cref="NodeOutputs.CreateImage"/>,</item>
    /// <item>report bad parameters or data by throwing; the evaluator turns it into a Failed status,</item>
    /// <item>do not write to fields of the node: the same node may later be evaluated
    /// on several images at once (batch), so all per-run data must stay in local variables,</item>
    /// <item>long loops (own algorithms) should call cancellationToken.ThrowIfCancellationRequested().</item>
    /// </list>
    /// <c>protected internal</c>: visible to derived classes (to override) and to Core (the evaluator),
    /// but not to the App, which must never run a node directly.
    /// </remarks>
    protected internal abstract void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken);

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
