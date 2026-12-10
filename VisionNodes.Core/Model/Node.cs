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
/// A node's "shape" is therefore immutable, which makes it safe to read from many threads. (Groups are the
/// one exception: the user adds ports to them - and every change replaces the port list, never edits it.)
/// </para>
/// </remarks>
public abstract class Node
{
    // Private mutable lists + public read-only views: derived classes add ports only
    // through AddInput/AddOutput (which validate), outside code can only read them.
    // COPY-ON-WRITE: a change never edits a list, it replaces it with a new one. A snapshot (MemberwiseClone,
    // see CreateSnapshot) keeps the old list, so a background evaluation never sees ports change under it.
    // Only a group's ports change after construction (the user adds and removes them); for every other node
    // the lists are built in the constructor and stay as they are.
    private List<PortDefinition> _inputs = new();
    private List<PortDefinition> _outputs = new();

    /// <summary>
    /// Identity of the node inside a graph and in project files.
    /// <c>internal set</c>: only Core (the project loader) may restore a saved id.
    /// </summary>
    public Guid Id { get; internal set; } = Guid.NewGuid();

    /// <summary>
    /// Parameter revision: changes every time a parameter actually changes.
    /// The evaluation cache compares it with the revision it computed the node for,
    /// so nobody has to remember to "mark the node dirty" by hand.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Values come from ONE counter shared by all nodes, not from a per-node "++".
    /// Undo and "Open project" create NEW node instances with the SAME ids. With a per-node counter
    /// a restored node could reach version 1 with a different parameter value than the cached
    /// entry that also says "version 1" for this id - and the cache would serve a stale image.
    /// A global counter never hands out the same number twice, so that cannot happen.
    /// (0 = "parameters never changed", i.e. the defaults - the same state for every instance.)
    /// </para>
    /// <para>
    /// Interlocked.Increment: parameters are edited on the UI thread, but nodes may also be created
    /// and configured on worker threads (batch, project loading), and the counter is shared.
    /// </para>
    /// </remarks>
    public long Version { get; private set; }

    private static long s_lastVersion;

    private static long NextVersion() => Interlocked.Increment(ref s_lastVersion);

    /// <summary>
    /// Forces recomputation of this node (and everything downstream) on the next evaluation,
    /// e.g. when the loaded image file was changed on disk by another program.
    /// </summary>
    public void Invalidate() => Version = NextVersion();

    /// <summary>
    /// Takes over the version of <paramref name="previous"/> - the same node before an undo / redo rebuilt the graph,
    /// with the same parameters - so the cache recognises its results (see GraphSerializer.KeepUnchangedVersions).
    /// </summary>
    internal void TakeVersionOf(Node previous) => Version = previous.Version;

    /// <summary>
    /// Bypassed ("muted"): the node does not compute; each output passes on the data of one of its inputs
    /// unchanged (see <see cref="GetBypassInput"/>), outputs without such an input carry nothing.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <c>internal set</c>: switching it can change the types further down the graph (a bypassed Grayscale
    /// passes COLOUR on), so outside Core it goes only through <see cref="Graph.TrySetBypassed"/>, which checks
    /// the wires first - the same rule as for connecting.
    /// </para>
    /// <para>
    /// Changing it bumps <see cref="Version"/> like a parameter: the cache then recomputes the node and
    /// everything downstream.
    /// </para>
    /// </remarks>
    public bool IsBypassed
    {
        get => _isBypassed;
        internal set => SetParameter(ref _isBypassed, value);
    }
    private bool _isBypassed;

    /// <summary>
    /// The output the editor shows in this node's thumbnail and in the big preview (the eye next to an output);
    /// null = the first image output. An editor hint saved with the node, like its position.
    /// </summary>
    /// <remarks>
    /// A plain property, NOT through SetParameter: what is shown changes nothing that is computed, so no new
    /// <see cref="Version"/> and no recomputation. Evaluation, batch runs and the Python export never read it. An id
    /// that names no image output (a port renamed in a newer version, a Python node's port removed) is ignored by the
    /// editor, which then shows the first image output again.
    /// </remarks>
    public string? PreviewOutputId { get; set; }

    /// <summary>
    /// The input whose data <paramref name="output"/> passes on while the node is bypassed, or null when no
    /// input carries the same KIND of data (the Objects count of Connected components: nothing to pass).
    /// </summary>
    /// <remarks>
    /// The inputs the output follows (<see cref="PortDefinition.TypeSources"/>) come first - "Result follows
    /// Image" is exactly the input that should come out - then the other inputs in declaration order. Same kind:
    /// any image type for an image output (Image / GrayImage / BinaryMask), otherwise the very same type.
    /// Whether the passed data really FITS the wires further down is checked by the graph, not here.
    /// </remarks>
    public PortDefinition? GetBypassInput(PortDefinition output)
    {
        ArgumentNullException.ThrowIfNull(output);
        IEnumerable<PortDefinition> candidates = output.TypeSources.Select(id => FindInput(id)!).Concat(_inputs);
        return candidates.FirstOrDefault(input =>
            input.Type == output.Type || (input.Type.IsImageChain() && output.Type.IsImageChain()));
    }

    /// <summary>A copy with another bypass state and the SAME version - for "what if" type checks only.</summary>
    /// <summary>
    /// Switches the bypass WITHOUT a new parameter version: only for a short "what if" check that is undone
    /// right away (Graph.TrySetBypassed inside a group). A real change goes through <see cref="IsBypassed"/>.
    /// </summary>
    internal void SetBypassedQuietly(bool bypassed) => _isBypassed = bypassed;

    internal Node WithBypass(bool bypassed)
    {
        var copy = (Node)MemberwiseClone();
        copy._isBypassed = bypassed;
        return copy;
    }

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
        Version = NextVersion();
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
    /// Changes the declared type of an existing output. ONLY for a group's input connection point while the
    /// group is being built - before anybody else has seen the node (see Grouping): its ports are otherwise
    /// as immutable as any other node's. "private protected" = derived classes in THIS assembly only.
    /// </summary>
    private protected void ChangeOutputType(string portId, PortType type) =>
        UpdateOutputs(p => string.Equals(p.Id, portId, StringComparison.Ordinal) ? p with { Type = type } : p);

    /// <summary>Replaces every output with <paramref name="change"/>(output) - in a NEW list (copy-on-write).</summary>
    private protected void UpdateOutputs(Func<PortDefinition, PortDefinition> change) => _outputs = _outputs.Select(change).ToList();

    /// <summary>Gives a port another display name (groups, nodes whose ports follow a parameter) - in a new list, like every change.</summary>
    private protected void RenamePort(string portId, bool input, string displayName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);
        PortDefinition Renamed(PortDefinition p) =>
            string.Equals(p.Id, portId, StringComparison.Ordinal) ? p with { DisplayName = displayName } : p;
        if (input)
        {
            _inputs = _inputs.Select(Renamed).ToList();
        }
        else
        {
            _outputs = _outputs.Select(Renamed).ToList();
        }
    }

    /// <summary>Removes a port (groups and their connection points, and nodes whose ports follow a parameter).</summary>
    private protected void RemovePort(string portId, bool input)
    {
        if (input)
        {
            _inputs = _inputs.Where(p => !string.Equals(p.Id, portId, StringComparison.Ordinal)).ToList();
        }
        else
        {
            _outputs = _outputs.Where(p => !string.Equals(p.Id, portId, StringComparison.Ordinal)).ToList();
        }
    }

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
    /// <param name="optional">The node runs also when nothing is connected here (see <see cref="PortDefinition.Optional"/>).</param>
    protected PortDefinition AddInput(string id, string displayName, PortType type, bool optional = false)
    {
        PortDefinition port = Add(ref _inputs, id, displayName, type, "input");
        if (!optional)
        {
            return port;
        }
        PortDefinition marked = port with { Optional = true };
        _inputs = [.. _inputs.Take(_inputs.Count - 1), marked]; // replace the one just added (a new list, as always)
        return marked;
    }

    /// <summary>Declares an output port. Call from the derived class constructor.</summary>
    /// <param name="typeFrom">
    /// Optional ids of inputs (declared BEFORE this output) whose types this output follows, e.g.
    /// <c>typeFrom: [InputPort]</c>; <paramref name="type"/> is then the most specific type the output can
    /// have. See <see cref="PortDefinition.TypeSources"/>.
    /// </param>
    /// <param name="optional">The node may leave it without a value (see <see cref="PortDefinition.Optional"/>).</param>
    protected PortDefinition AddOutput(string id, string displayName, PortType type,
        IReadOnlyList<string>? typeFrom = null, bool optional = false)
    {
        foreach (string inputId in typeFrom ?? [])
        {
            // Declaration mistakes are programming errors: fail when the node class is first constructed.
            PortDefinition input = FindInput(inputId)
                ?? throw new InvalidOperationException(
                    $"Node '{GetType().Name}': output '{id}' follows input '{inputId}', which is not declared (yet).");
            if (!type.IsImageChain() || !input.Type.IsImageChain())
            {
                throw new InvalidOperationException(
                    $"Node '{GetType().Name}': only image outputs can follow an image input (output '{id}').");
            }
            // The output can never be MORE general than what the input accepts at most - "follows the
            // input" would be meaningless. (E.g. input GrayImage + output type Image makes no sense.)
            if (!type.CanConnectTo(input.Type))
            {
                throw new InvalidOperationException(
                    $"Node '{GetType().Name}': output '{id}' ({type}) cannot be more general than input '{inputId}' ({input.Type}).");
            }
        }
        PortDefinition port = Add(ref _outputs, id, displayName, type, "output", typeFrom ?? []);
        if (!optional)
        {
            return port;
        }
        PortDefinition marked = port with { Optional = true };
        _outputs = [.. _outputs.Take(_outputs.Count - 1), marked]; // replace the one just added (a new list, as always)
        return marked;
    }

    /// <summary>
    /// The most general type <paramref name="output"/> can ever have, whatever is connected - e.g. for the
    /// palette, which shows node types without any connections. Gaussian blur: Image.
    /// </summary>
    // Aggregate = "fold": start with output.Type and widen it with every followed input's type in turn.
    public PortType GetWidestType(PortDefinition output) =>
        output.TypeSources.Aggregate(output.Type, (type, inputId) => type.Widen(FindInput(inputId)!.Type));

    /// <summary>
    /// Every type <paramref name="output"/> can have, depending on what is connected: one type for a fixed
    /// output; for Gaussian blur [Image, GrayImage]; for Morphology [GrayImage, BinaryMask].
    /// </summary>
    /// <remarks>
    /// With several followed inputs every combination is possible, but on a chain of types the result of
    /// a combination is simply the widest type in it - so the union over the single inputs is enough.
    /// </remarks>
    public IReadOnlyList<PortType> GetPossibleTypes(PortDefinition output) =>
        output.FollowsInputs
            ? output.TypeSources
                .SelectMany(inputId => FindInput(inputId)!.Type.AcceptedTypes())
                .Select(t => t.Widen(output.Type))
                .Distinct()
                .Order() // enum order: Image, GrayImage, BinaryMask - the same order as AcceptedTypes
                .ToList()
            : [output.Type];

    private PortDefinition Add(ref List<PortDefinition> ports, string id, string displayName, PortType type, string kind,
        IReadOnlyList<string>? typeFrom = null)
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

        var port = new PortDefinition(id, displayName, type) { TypeSources = typeFrom ?? [] };
        ports = [.. ports, port]; // a new list (see _inputs)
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
