using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;

namespace VisionNodes.Core.Groups;

/// <summary>One input or output of a group: what it is called and which type it declares.</summary>
public sealed record GroupPort(string Id, string Name, PortType Type);

/// <summary>A parameter of a node inside a group, shown and edited on the group itself.</summary>
/// <param name="NodeId">The node that owns the parameter - anywhere inside the group, also in a nested group.</param>
/// <param name="Parameter">The parameter's property name (ParameterDescriptor.Name).</param>
public sealed record ExposedParameter(Guid NodeId, string Parameter);

/// <summary>
/// A group (subgraph): several nodes collapsed into ONE node. Inside it is a whole <see cref="Graph"/> of its
/// own, with two connection points - <see cref="GroupInputNode"/> (what enters the group) and
/// <see cref="GroupOutputNode"/> (what leaves it).
/// </summary>
/// <remarks>
/// <para>
/// The group never computes anything itself. Before an evaluation the graph is FLATTENED
/// (<see cref="Graph.CreateSnapshot"/>): the group is replaced by its content and the wires go straight
/// through the connection points. So the evaluator, the cache and the batch runner do not know groups exist,
/// a parameter changed inside a group recomputes exactly the nodes after it, and a node inside keeps its own
/// thumbnail and time. Only a BYPASSED group stays one node: it passes its input on like any bypassed node.
/// </para>
/// <para>
/// The ports come from the wires that crossed the selection when the group was created
/// (<see cref="Grouping.Group"/>); inside, the user may add more (<see cref="AddGroupInput"/>,
/// <see cref="AddGroupOutput"/>) and remove them. Every change replaces the port lists instead of editing
/// them, so a snapshot keeps the ports it was made with. Editing inside may rewire anything, as long as the
/// wires OUTSIDE stay valid (Graph checks that).
/// </para>
/// <para>
/// Compared with SmartExchanger: there a "group" was only a visual frame. Here it is a real subgraph, which
/// is what makes it reusable (templates, copy and paste) and lets it hide its inner workings.
/// </para>
/// </remarks>
[Node(TypeId, "Group", Category = "Groups", Hidden = true,
    Description = "Several nodes collapsed into one. Double-click it to edit what is inside.")]
public sealed class GroupNode : Node
{
    public const string TypeId = "group.subgraph";

    private readonly List<ExposedParameter> _exposed = new();
    private Graph? _inner;
    private GroupInputNode? _inputNode;
    private GroupOutputNode? _outputNode;

    /// <summary>The name on the node's header and in the path above the canvas.</summary>
    [Param("Name", Description = "Shown on the group's header and in the path above the canvas when you are inside it.")]
    public string Name
    {
        get => _name;
        set => SetParameter(ref _name, string.IsNullOrWhiteSpace(value) ? "Group" : value.Trim());
    }
    private string _name = "Group";

    /// <summary>What is inside. Edited like the main graph; its wires to the outside go through the connection points.</summary>
    public Graph Inner => _inner ?? throw NotBuilt();

    /// <summary>The connection point inside whose outputs are this group's inputs.</summary>
    public GroupInputNode InputNode => _inputNode ?? throw NotBuilt();

    /// <summary>The connection point inside whose inputs are this group's outputs.</summary>
    public GroupOutputNode OutputNode => _outputNode ?? throw NotBuilt();

    /// <summary>Parameters of inner nodes shown on the group (in this order).</summary>
    public IReadOnlyList<ExposedParameter> Exposed => _exposed;

    /// <summary>
    /// Fills a freshly created group: content, connection points and the outputs' declared types. Once only,
    /// before the group is added to a graph.
    /// </summary>
    internal void Build(Graph inner, GroupInputNode inputNode, GroupOutputNode outputNode, IReadOnlyList<GroupPort> outputs)
    {
        if (_inner is not null)
        {
            throw new InvalidOperationException("The group has already been built.");
        }
        _inner = inner;
        _inputNode = inputNode;
        _outputNode = outputNode;

        foreach (PortDefinition port in inputNode.Outputs)
        {
            AddInput(port.Id, port.DisplayName, port.Type);
        }
        foreach (GroupPort port in outputs)
        {
            AddOutput(port.Id, port.Name, port.Type, FollowedInputs(port));
        }
    }

    /// <summary>
    /// Which image inputs this output follows (PortDefinition.TypeSources): those that change its type when
    /// they get wider. Used for the bypass (which input passes through) and for the "may become" hints.
    /// Found by trying it out: every input alone at its widest, the others as narrow as possible.
    /// </summary>
    private List<string> FollowedInputs(GroupPort output)
    {
        // (Called before the output port exists: ResolveOutput may only run when something is wired inside.)
        if (!output.Type.IsImageChain() || Inner.GetInputConnection(OutputNode.Id, output.Id) is null)
        {
            return [];
        }
        PortType Narrow(string inputId) => OutputTypes.Optimistic(FindInput(inputId)!.Type);
        PortType baseline = ResolveOutput(output.Id, Narrow);
        return Inputs
            .Where(input => input.Type.IsImageChain() && output.Type.CanConnectTo(input.Type))
            .Where(input => ResolveOutput(output.Id, id => id == input.Id ? input.Type : Narrow(id)) != baseline)
            .Select(input => input.Id)
            .ToList();
    }

    /// <summary>
    /// The current type of one of the group's outputs: whatever is wired into the output connection point
    /// inside, resolved with <paramref name="inputType"/> as the types arriving at the group's inputs.
    /// </summary>
    internal PortType ResolveOutput(string outputPortId, Func<string, PortType> inputType)
    {
        Connection? wire = Inner.GetInputConnection(OutputNode.Id, outputPortId);
        return wire is null
            ? FindOutput(outputPortId)!.Type // nothing inside: nothing comes out, the declared type keeps wires valid
            : OutputTypes.Resolve(id => Inner.FindNode(id)!, Inner.GetInputConnection, wire.SourceNodeId, wire.SourcePortId,
                inputType);
    }

    // ---- the user changes the group's ports (inside the group) ----

    /// <summary>
    /// Adds an input to the group: a new output of the input connection point, of <paramref name="type"/> - the
    /// widest type it may carry (inner wires are checked against it). Unconnected on both sides.
    /// </summary>
    /// <param name="name">Wanted name; made unique ("Image 2") if needed.</param>
    public GroupPort AddGroupInput(string name, PortType type)
    {
        var port = new GroupPort(NewId("in", Inputs), UniqueName(name, Inputs), type);
        InputNode.AddPort(port);
        AddInput(port.Id, port.Name, port.Type);
        return port;
    }

    /// <summary>
    /// Adds an output to the group: a new input of the output connection point. <paramref name="type"/> is what it
    /// declares while nothing is wired inside; once something is, the real type comes from the content.
    /// </summary>
    public GroupPort AddGroupOutput(string name, PortType type)
    {
        var port = new GroupPort(NewId("out", Outputs), UniqueName(name, Outputs), type);
        OutputNode.AddPort(port);
        AddOutput(port.Id, port.Name, port.Type);
        return port;
    }

    /// <summary>
    /// Removes one of the group's inputs or outputs, with every wire on it - inside and outside the group.
    /// Always safe for the types: removing wires can only make types narrower.
    /// </summary>
    /// <returns>False when the group has no such port.</returns>
    public bool RemoveGroupPort(string portId)
    {
        Graph? outside = Inner.Parent;
        if (FindInput(portId) is not null)
        {
            DisconnectAll(Inner, w => w.SourceNodeId == InputNode.Id && w.SourcePortId == portId);
            if (outside is not null)
            {
                DisconnectAll(outside, w => w.TargetNodeId == Id && w.TargetPortId == portId);
            }
            InputNode.RemovePort(portId);
            RemovePort(portId, input: true);
            // An output may have followed this input's type (bypass, hints): it no longer can.
            UpdateOutputs(p => p.TypeSources.Contains(portId) ? p with { TypeSources = p.TypeSources.Where(s => s != portId).ToList() } : p);
            return true;
        }
        if (FindOutput(portId) is not null)
        {
            DisconnectAll(Inner, w => w.TargetNodeId == OutputNode.Id && w.TargetPortId == portId);
            if (outside is not null)
            {
                DisconnectAll(outside, w => w.SourceNodeId == Id && w.SourcePortId == portId);
            }
            OutputNode.RemovePort(portId);
            RemovePort(portId, input: false);
            return true;
        }
        return false;
    }

    /// <summary>
    /// Renames one of the group's inputs or outputs - on the group and on its connection point inside. Only the
    /// name changes (the id stays, so wires and project files are not affected).
    /// </summary>
    /// <returns>The name given (made unique among the other ports of that side), or null for an unknown port.</returns>
    public string? RenameGroupPort(string portId, string name)
    {
        bool isInput = FindInput(portId) is not null;
        if (!isInput && FindOutput(portId) is null)
        {
            return null;
        }
        IReadOnlyList<PortDefinition> others = (isInput ? Inputs : Outputs).Where(p => p.Id != portId).ToList();
        string unique = UniqueName(name, others);
        if (isInput)
        {
            InputNode.RenamePort(portId, unique);
        }
        else
        {
            OutputNode.RenamePort(portId, unique);
        }
        RenamePort(portId, isInput, unique);
        return unique;
    }

    /// <summary>The group's ports with nothing wired to them INSIDE the group: they carry nothing.</summary>
    public IReadOnlyList<string> PortsUnusedInside() =>
        Inputs.Where(p => !Inner.Connections.Any(w => w.SourceNodeId == InputNode.Id && w.SourcePortId == p.Id))
            .Concat(Outputs.Where(p => Inner.GetInputConnection(OutputNode.Id, p.Id) is null))
            .Select(p => p.Id)
            .ToList();

    private static void DisconnectAll(Graph graph, Func<Connection, bool> which)
    {
        foreach (Connection wire in graph.Connections.Where(which).ToList())
        {
            graph.Disconnect(wire);
        }
    }

    // "in1", "in2"...: the first number not used yet (ids end up in project files and wires).
    private static string NewId(string prefix, IReadOnlyList<PortDefinition> ports)
    {
        for (int n = ports.Count + 1; ; n++)
        {
            string id = $"{prefix}{n}";
            if (ports.All(p => p.Id != id))
            {
                return id;
            }
        }
    }

    // "Image" taken -> "Image 2": two equal names on one node would be confusing.
    private static string UniqueName(string name, IReadOnlyList<PortDefinition> ports)
    {
        string clean = string.IsNullOrWhiteSpace(name) ? "Port" : name.Trim();
        string candidate = clean;
        for (int n = 2; ports.Any(p => string.Equals(p.DisplayName, candidate, StringComparison.OrdinalIgnoreCase)); n++)
        {
            candidate = $"{clean} {n}";
        }
        return candidate;
    }

    /// <summary>A node anywhere inside this group, nested groups included; null if there is none.</summary>
    public Node? FindInside(Guid nodeId)
    {
        if (Inner.FindNode(nodeId) is { } node)
        {
            return node;
        }
        foreach (GroupNode nested in Inner.Nodes.OfType<GroupNode>())
        {
            if (nested.FindInside(nodeId) is { } found)
            {
                return found;
            }
        }
        return null;
    }

    /// <summary>Shows a parameter of an inner node on the group. False if it is already shown.</summary>
    /// <exception cref="ArgumentException">The node is not inside this group.</exception>
    public bool Expose(Guid nodeId, string parameter)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(parameter);
        if (FindInside(nodeId) is null or GroupInputNode or GroupOutputNode)
        {
            throw new ArgumentException($"Node '{nodeId}' is not inside the group '{Name}'.", nameof(nodeId));
        }
        var exposed = new ExposedParameter(nodeId, parameter);
        if (_exposed.Contains(exposed))
        {
            return false;
        }
        _exposed.Add(exposed);
        return true;
    }

    /// <summary>Stops showing a parameter on the group. False if it was not shown.</summary>
    public bool Unexpose(Guid nodeId, string parameter) => _exposed.Remove(new ExposedParameter(nodeId, parameter));

    /// <summary>
    /// Never called: groups are expanded before an evaluation, and a bypassed group takes the bypass path.
    /// Throwing (instead of silently producing nothing) makes a wrong use visible at once.
    /// </summary>
    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("A group is expanded into its nodes before evaluation; it never runs itself.");

    private static InvalidOperationException NotBuilt() => new("The group has not been built yet.");
}
