using System.Text.Json;

namespace VisionNodes.Core.Serialization;

/// <summary>
/// On-disk (JSON) representation of a graph. Pure data, no behaviour.
/// Ported from SmartExchanger (Models/GraphDocument.cs).
/// </summary>
/// <remarks>
/// Deliberately separate from the runtime graph model: the file format can stay
/// stable (and be migrated by <see cref="FormatVersion"/>) while the model evolves.
/// The same document is used for saving projects, running pipelines from the CLI
/// and (later) snapshot-based undo/redo.
/// </remarks>
public sealed class GraphDocument
{
    public const int CurrentFormatVersion = 1;

    public int FormatVersion { get; init; } = CurrentFormatVersion;

    public List<NodeDocument> Nodes { get; init; } = new();

    public List<ConnectionDocument> Connections { get; init; } = new();

    /// <summary>
    /// Editor annotations: frames that group nodes visually and carry a comment. Not part of the graph -
    /// a batch run or the CLI ignores them. Missing in older files: the default (empty) list is kept, so
    /// adding this did not need a new FormatVersion.
    /// </summary>
    public List<FrameDocument> Frames { get; init; } = new();
}

/// <summary>
/// A frame on the canvas: a coloured rectangle with a title and an optional comment - or, with a
/// <see cref="Kind"/>, a comment note (Info, Todo, Warning...). Both are pure editor data: the graph never reads them.
/// </summary>
/// <remarks>
/// A record: copies are made with "with { X = ... }", which keeps every other field - also the ones added later
/// (a copy that lists the fields one by one silently dropped a new one).
/// </remarks>
public sealed record FrameDocument
{
    public Guid Id { get; init; }

    public string Title { get; init; } = "";

    /// <summary>Free text shown inside the frame (notes, explanation of the pipeline stage).</summary>
    public string Text { get; init; } = "";

    /// <summary>Colour NAME ("Blue", "Green"...), interpreted by the editor; unknown names fall back to gray.</summary>
    public string Color { get; init; } = "";

    public double X { get; init; }

    public double Y { get; init; }

    public double Width { get; init; }

    public double Height { get; init; }

    /// <summary>
    /// A comment instead of a frame: its kind's NAME ("Info", "Warning"...), interpreted by the editor (an unknown name
    /// is shown as Info). Null = a frame - left out of the file, so frames look exactly as before.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Kind { get; init; }

    /// <summary>Comments: when it was added (UTC in the file, shown in local time). Null for frames.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? Created { get; init; }
}

public sealed class NodeDocument
{
    public Guid Id { get; init; }

    /// <summary>Stable node type identifier, e.g. "morphology.opening". Never a CLR type name.</summary>
    public required string TypeId { get; init; }

    /// <summary>Editor position. Ignored when the graph runs headless (CLI / batch).</summary>
    public double X { get; init; }

    public double Y { get; init; }

    /// <summary>
    /// Switched off by the user (Node.IsBypassed). Left out of the file when false, so projects without
    /// bypassed nodes look exactly as before - and older files simply read as "not bypassed".
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Bypassed { get; init; }

    /// <summary>
    /// The output the editor previews (Node.PreviewOutputId). Left out when it is the default (the first image output),
    /// so older files and most nodes look exactly as before.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Preview { get; init; }

    /// <summary>
    /// Node-specific parameters. Kept as raw JSON so each node type owns its own
    /// state shape and the document does not need to know about it.
    /// </summary>
    public JsonElement State { get; init; }

    /// <summary>
    /// Only for a group (GroupNode): its ports and its content. Left out of the file for every other node.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public GroupDocument? Group { get; init; }
}

/// <summary>
/// A group in the project file: a whole graph document of its own (nodes with their positions INSIDE the
/// group, wires, frames), its ports, the ids of its two connection points and the exposed parameters.
/// </summary>
/// <remarks>
/// Node ids are unique in the WHOLE file, groups included: an evaluation expands the groups into one flat
/// graph, where every node is found by its id.
/// </remarks>
public sealed class GroupDocument
{
    public List<GroupPortDocument> Inputs { get; init; } = new();

    public List<GroupPortDocument> Outputs { get; init; } = new();

    /// <summary>The "Group input" node in <see cref="Graph"/>.</summary>
    public Guid InputNodeId { get; init; }

    /// <summary>The "Group output" node in <see cref="Graph"/>.</summary>
    public Guid OutputNodeId { get; init; }

    public GraphDocument Graph { get; init; } = new();

    public List<ExposedParameterDocument> Exposed { get; init; } = new();
}

public sealed class GroupPortDocument
{
    public required string Id { get; init; }

    public required string Name { get; init; }

    /// <summary>The declared type (an enum name in the file, thanks to the enum converter).</summary>
    public Model.PortType Type { get; init; }
}

public sealed class ExposedParameterDocument
{
    public Guid NodeId { get; init; }

    public required string Parameter { get; init; }
}

public sealed class ConnectionDocument
{
    public Guid SourceNodeId { get; init; }

    public required string SourcePortId { get; init; }

    public Guid TargetNodeId { get; init; }

    public required string TargetPortId { get; init; }
}
