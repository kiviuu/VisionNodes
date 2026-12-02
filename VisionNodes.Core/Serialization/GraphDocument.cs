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

/// <summary>A frame on the canvas: a coloured rectangle with a title and an optional comment.</summary>
public sealed class FrameDocument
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
    /// Node-specific parameters. Kept as raw JSON so each node type owns its own
    /// state shape and the document does not need to know about it.
    /// </summary>
    public JsonElement State { get; init; }
}

public sealed class ConnectionDocument
{
    public Guid SourceNodeId { get; init; }

    public required string SourcePortId { get; init; }

    public Guid TargetNodeId { get; init; }

    public required string TargetPortId { get; init; }
}
