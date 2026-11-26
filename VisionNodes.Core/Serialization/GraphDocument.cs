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
