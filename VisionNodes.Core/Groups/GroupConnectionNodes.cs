using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;

namespace VisionNodes.Core.Groups;

/// <summary>
/// Inside a group: where the wires from OUTSIDE come in. Each output is one input of the group.
/// </summary>
/// <remarks>
/// <para>
/// Its output types are the group inputs' DECLARED types: the widest type the content accepts, chosen when
/// the group was created. Inside the group nothing more is known (the group may be fed with anything up to
/// that type), so inner wires are checked against it - which keeps them valid whatever arrives from outside.
/// </para>
/// <para>Created only together with its group; it cannot be deleted, copied or bypassed.</para>
/// </remarks>
[Node("group.input", "Group input", Category = "Groups", Hidden = true,
    Description = "Inside a group: the data that enters the group from outside.")]
public sealed class GroupInputNode : Node
{
    /// <summary>One output per group input. Once only, before the node is added to a graph.</summary>
    internal void Build(IEnumerable<GroupPort> ports)
    {
        foreach (GroupPort port in ports)
        {
            AddOutput(port.Id, port.Name, port.Type);
        }
    }

    /// <summary>Widens a port while the group is being built (Grouping), before anybody else sees the node.</summary>
    internal void SetPortType(string portId, PortType type) => ChangeOutputType(portId, type);

    /// <summary>A new group input (GroupNode.AddGroupInput keeps the group's own input in step).</summary>
    internal void AddPort(GroupPort port) => AddOutput(port.Id, port.Name, port.Type);

    internal void RemovePort(string portId) => RemovePort(portId, input: false);

    internal void RenamePort(string portId, string name) => RenamePort(portId, input: false, name);

    /// <summary>Never called: groups are expanded before evaluation (wires go straight through this point).</summary>
    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("A group input is only a connection point; it never runs itself.");
}

/// <summary>
/// Inside a group: where the results LEAVE the group. Each input is one output of the group.
/// </summary>
/// <remarks>
/// An image input accepts every image type (Image accepts gray images and masks too): what the group's output
/// becomes is decided by what is wired here, and the wires OUTSIDE the group are checked against that
/// whenever the content changes (Graph).
/// </remarks>
[Node("group.output", "Group output", Category = "Groups", Hidden = true,
    Description = "Inside a group: the results that leave the group.")]
public sealed class GroupOutputNode : Node
{
    /// <summary>One input per group output. Once only, before the node is added to a graph.</summary>
    internal void Build(IEnumerable<GroupPort> ports)
    {
        foreach (GroupPort port in ports)
        {
            AddPort(port);
        }
    }

    /// <summary>A new group output (GroupNode.AddGroupOutput keeps the group's own output in step).</summary>
    internal void AddPort(GroupPort port) => AddInput(port.Id, port.Name, port.Type.IsImageChain() ? PortType.Image : port.Type);

    internal void RemovePort(string portId) => RemovePort(portId, input: true);

    internal void RenamePort(string portId, string name) => RenamePort(portId, input: true, name);

    /// <summary>Never called: groups are expanded before evaluation (wires go straight through this point).</summary>
    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("A group output is only a connection point; it never runs itself.");
}
