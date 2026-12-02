using System.Text.Json;
using VisionNodes.Core.IO;
using VisionNodes.Core.Model;
using VisionNodes.Core.Registry;

namespace VisionNodes.Core.Serialization;

/// <summary>Position of a node on the editor canvas. UI data, but saved with the project.</summary>
public readonly record struct NodePosition(double X, double Y);

/// <summary>A graph restored from a document, plus the editor data that does not live in Core nodes.</summary>
public sealed record GraphLoadResult(
    Graph Graph,
    IReadOnlyDictionary<Guid, NodePosition> Positions,
    IReadOnlyList<string> Warnings)
{
    /// <summary>Frames of the editor, passed through unchanged (Core does nothing with them).</summary>
    public IReadOnlyList<FrameDocument> Frames { get; init; } = [];
}

/// <summary>
/// Converts between the live <see cref="Graph"/> and the on-disk <see cref="GraphDocument"/>.
/// </summary>
/// <remarks>
/// Generic thanks to <see cref="NodeRegistry"/>: node state = all [Param] properties, so there is
/// no per-node-type code here (SmartExchanger's NodeStateSerializer needed a switch case
/// for every node, in both directions).
/// </remarks>
public static class GraphSerializer
{
    /// <param name="projectDirectory">
    /// Folder of the project file; file/folder parameters are stored relative to it.
    /// Null = keep paths absolute (in-memory snapshots, e.g. undo history: they must stay valid even if
    /// the project is later saved to another folder).
    /// </param>
    /// <param name="positions">Canvas positions from the editor; missing nodes get (0, 0).</param>
    /// <param name="frames">Frames of the editor, stored as they are.</param>
    public static GraphDocument ToDocument(Graph graph, NodeRegistry registry, string? projectDirectory,
        IReadOnlyDictionary<Guid, NodePosition>? positions = null, IReadOnlyList<FrameDocument>? frames = null)
    {
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentNullException.ThrowIfNull(registry);

        var nodes = new List<NodeDocument>(graph.Nodes.Count);
        foreach (Node node in graph.Nodes)
        {
            NodeDescriptor descriptor = registry.GetDescriptor(node);
            NodePosition position = positions?.GetValueOrDefault(node.Id) ?? default;
            nodes.Add(new NodeDocument
            {
                Id = node.Id,
                TypeId = descriptor.TypeId,
                X = position.X,
                Y = position.Y,
                Bypassed = node.IsBypassed,
                State = CaptureState(node, descriptor, projectDirectory)
            });
        }

        var connections = graph.Connections
            .Select(c => new ConnectionDocument
            {
                SourceNodeId = c.SourceNodeId,
                SourcePortId = c.SourcePortId,
                TargetNodeId = c.TargetNodeId,
                TargetPortId = c.TargetPortId
            })
            .ToList();

        return new GraphDocument { Nodes = nodes, Connections = connections, Frames = frames?.ToList() ?? [] };
    }

    /// <summary>
    /// Rebuilds a graph. Throws <see cref="InvalidDataException"/> when the document cannot be
    /// loaded faithfully (unknown node type, broken connection, wrong parameter value).
    /// Unknown parameters are only reported as warnings.
    /// </summary>
    public static GraphLoadResult FromDocument(GraphDocument document, NodeRegistry registry, string? projectDirectory)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(registry);

        // Structure first (ids, required fields, dangling connections): after this,
        // Graph.Connect cannot be called with an unknown node id.
        GraphDocumentFile.Validate(document);

        var graph = new Graph();
        var positions = new Dictionary<Guid, NodePosition>();
        var warnings = new List<string>();

        foreach (NodeDocument nodeDocument in document.Nodes)
        {
            // Throwing instead of skipping: silently dropping a node would change what a batch
            // pipeline does without anybody noticing.
            NodeDescriptor descriptor = registry.Find(nodeDocument.TypeId)
                ?? throw new InvalidDataException(
                    $"Unknown node type '{nodeDocument.TypeId}'. The project may come from a newer version of VisionNodes.");

            Node node = descriptor.Create();
            node.Id = nodeDocument.Id; // internal setter: only Core may restore identities
            RestoreState(node, descriptor, nodeDocument.State, projectDirectory, warnings);
            // Set BEFORE the wires are connected: Graph.Connect then checks them with the passed-on types, the
            // same way they were checked when the project was saved.
            node.IsBypassed = nodeDocument.Bypassed;

            graph.AddNode(node);
            positions[node.Id] = new NodePosition(nodeDocument.X, nodeDocument.Y);
        }

        // Connections go through Graph.Connect, so a hand-edited file gets exactly the same
        // checks (types, one wire per input, no cycles) as a wire drawn in the editor.
        foreach (ConnectionDocument c in document.Connections)
        {
            ConnectResult result = graph.Connect(c.SourceNodeId, c.SourcePortId, c.TargetNodeId, c.TargetPortId);
            if (!result.IsSuccess)
            {
                throw new InvalidDataException(
                    $"Invalid connection {c.SourceNodeId}:{c.SourcePortId} -> {c.TargetNodeId}:{c.TargetPortId}: {result.Message}");
            }
        }

        return new GraphLoadResult(graph, positions, warnings) { Frames = document.Frames.ToList() };
    }

    private static JsonElement CaptureState(Node node, NodeDescriptor descriptor, string? projectDirectory)
    {
        var state = new Dictionary<string, object?>();
        foreach (ParameterDescriptor parameter in descriptor.Parameters)
        {
            object? value = parameter.GetValue(node);
            // No project folder (in-memory snapshot): leave the path absolute.
            if (parameter.Kind is ParamKind.FilePath or ParamKind.FolderPath && projectDirectory is not null)
            {
                value = ProjectPaths.ToStoredPath((string?)value, projectDirectory);
            }
            // Dictionary keys are not touched by PropertyNamingPolicy, so convert explicitly.
            state[JsonNamingPolicy.CamelCase.ConvertName(parameter.Name)] = value;
        }

        // Values typed as object are serialized by their RUNTIME type (double, bool, enum...),
        // and the enum converter in GraphJsonOptions writes enums as names.
        return JsonSerializer.SerializeToElement(state, GraphJsonOptions.Instance);
    }

    private static void RestoreState(Node node, NodeDescriptor descriptor, JsonElement state, string? projectDirectory,
        List<string> warnings)
    {
        if (state.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException($"State of node '{node.Id}' must be a JSON object.");
        }

        // Parameters missing from the file keep their defaults: a project saved before a new
        // parameter was added still loads (forward compatibility of the format).
        foreach (JsonProperty property in state.EnumerateObject())
        {
            ParameterDescriptor? parameter = descriptor.FindParameter(property.Name);
            if (parameter is null)
            {
                warnings.Add($"Node '{descriptor.DisplayName}' ({node.Id}): unknown parameter '{property.Name}' was ignored.");
                continue;
            }

            object? value;
            try
            {
                value = property.Value.Deserialize(parameter.ValueType, GraphJsonOptions.Instance);
            }
            catch (JsonException ex)
            {
                throw new InvalidDataException(
                    $"Node '{descriptor.DisplayName}' ({node.Id}): invalid value for '{parameter.Name}'.", ex);
            }

            if (parameter.Kind is ParamKind.FilePath or ParamKind.FolderPath && value is string stored &&
                !string.IsNullOrWhiteSpace(stored) && projectDirectory is not null)
            {
                value = ProjectPaths.ResolveStoredPath(stored, projectDirectory);
            }
            parameter.SetValue(node, value);
        }
    }
}
