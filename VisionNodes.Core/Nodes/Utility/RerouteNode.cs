using System.ComponentModel;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;

namespace VisionNodes.Core.Nodes.Utility;

/// <summary>What kind of data a reroute point carries - fixed when it is put on a wire.</summary>
public enum RerouteKind
{
    [Description("Any image (colour, gray, mask): passes on exactly what arrives.")]
    Image,

    [Description("A label map.")]
    Labels,

    [Description("A number.")]
    Number,

    [Description("A table.")]
    Table
}

/// <summary>
/// A reroute point: a dot on a wire that lets the user route it around other nodes. It passes its input on
/// unchanged and costs nothing - it is expanded away before evaluation (GraphFlattener) and left out of a Python
/// export, exactly like a group's connection points.
/// </summary>
/// <remarks>
/// <para>
/// Its ports depend on <see cref="Carries"/>: an image reroute follows its input's type (a mask stays a mask), the
/// other kinds keep their type. The kind is a parameter so that the project file restores the right ports before
/// the wires are connected (the loader sets parameters first).
/// </para>
/// <para>Created by the editor (double-click on a wire), never from the palette: hence Hidden.</para>
/// </remarks>
[Node(TypeId, "Reroute", Category = "Utility", Hidden = true,
    Description = "A point on a wire to route it around other nodes. Passes its input on unchanged.")]
public sealed class RerouteNode : Node
{
    public const string TypeId = "utility.reroute";
    public const string InputPort = "in";
    public const string OutputPort = "out";

    public RerouteNode() => BuildPorts();

    /// <summary>The kind of data on the wire. Set when the point is created; changing it later would break the wires.</summary>
    [Param("Carries", Description = "The kind of data on the wire (set when the point is created).")]
    public RerouteKind Carries
    {
        get => _carries;
        set
        {
            if (SetParameter(ref _carries, value))
            {
                BuildPorts();
            }
        }
    }
    private RerouteKind _carries = RerouteKind.Image;

    /// <summary>The kind for a wire that carries <paramref name="type"/>.</summary>
    public static RerouteKind KindOf(PortType type) => type switch
    {
        PortType.Labels => RerouteKind.Labels,
        PortType.Number => RerouteKind.Number,
        PortType.Table => RerouteKind.Table,
        _ => RerouteKind.Image
    };

    private void BuildPorts()
    {
        RemovePort(InputPort, input: true);
        RemovePort(OutputPort, input: false);
        switch (_carries)
        {
            case RerouteKind.Image:
                // Accepts every image; the output follows what arrives (BinaryMask = the narrowest, widened by the input).
                AddInput(InputPort, "In", PortType.Image);
                AddOutput(OutputPort, "Out", PortType.BinaryMask, typeFrom: [InputPort]);
                break;
            default:
                PortType type = _carries switch
                {
                    RerouteKind.Labels => PortType.Labels,
                    RerouteKind.Number => PortType.Number,
                    _ => PortType.Table
                };
                AddInput(InputPort, "In", type);
                AddOutput(OutputPort, "Out", type);
                break;
        }
    }

    /// <summary>Never called: reroute points are expanded away before evaluation.</summary>
    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("A reroute point is expanded away before evaluation; it never runs itself.");
}
