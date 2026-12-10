using System.Text.Json;
using VisionNodes.Core.Groups;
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

    /// <summary>Frames inside groups, by group id (each group's content has its own canvas).</summary>
    public IReadOnlyDictionary<Guid, IReadOnlyList<FrameDocument>> GroupFrames { get; init; } =
        new Dictionary<Guid, IReadOnlyList<FrameDocument>>();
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
    /// <param name="positions">
    /// Canvas positions from the editor, of ALL nodes - those inside groups too (ids are unique everywhere);
    /// missing nodes get (0, 0).
    /// </param>
    /// <param name="frames">Frames of the main graph, stored as they are.</param>
    /// <param name="groupFrames">Frames inside groups, by group id.</param>
    public static GraphDocument ToDocument(Graph graph, NodeRegistry registry, string? projectDirectory,
        IReadOnlyDictionary<Guid, NodePosition>? positions = null, IReadOnlyList<FrameDocument>? frames = null,
        IReadOnlyDictionary<Guid, IReadOnlyList<FrameDocument>>? groupFrames = null)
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
                Preview = node.PreviewOutputId,
                State = CaptureState(node, descriptor, projectDirectory),
                // A group's content is a whole document of its own: the same method, one level deeper.
                Group = node is GroupNode group ? GroupToDocument(group, registry, projectDirectory, positions, groupFrames) : null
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

    private static GroupDocument GroupToDocument(GroupNode group, NodeRegistry registry, string? projectDirectory,
        IReadOnlyDictionary<Guid, NodePosition>? positions, IReadOnlyDictionary<Guid, IReadOnlyList<FrameDocument>>? groupFrames) => new()
    {
        Inputs = group.Inputs.Select(PortDocument).ToList(),
        Outputs = group.Outputs.Select(PortDocument).ToList(),
        InputNodeId = group.InputNode.Id,
        OutputNodeId = group.OutputNode.Id,
        Graph = ToDocument(group.Inner, registry, projectDirectory, positions, groupFrames?.GetValueOrDefault(group.Id), groupFrames),
        // Only parameters whose node still exists (it may have been deleted inside the group meanwhile).
        Exposed = group.Exposed
            .Where(e => group.FindInside(e.NodeId) is not null)
            .Select(e => new ExposedParameterDocument { NodeId = e.NodeId, Parameter = e.Parameter })
            .ToList()
    };

    private static GroupPortDocument PortDocument(PortDefinition port) =>
        new() { Id = port.Id, Name = port.DisplayName, Type = port.Type };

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

        var context = new LoadContext(registry, projectDirectory);
        Graph graph = BuildGraph(document, context, connectionPoint: null);
        return new GraphLoadResult(graph, context.Positions, context.Warnings)
        {
            Frames = document.Frames.ToList(),
            GroupFrames = context.GroupFrames
        };
    }

    /// <summary>One graph level: the project, or the content of a group (then with its connection points).</summary>
    /// <param name="connectionPoint">
    /// Gives a group's "Group input" / "Group output" node its ports - they are the group's, stored in the group
    /// document. Null outside a group, where such a node must not appear.
    /// </param>
    private static Graph BuildGraph(GraphDocument document, LoadContext context, Action<Node>? connectionPoint)
    {
        var graph = new Graph();
        foreach (NodeDocument nodeDocument in document.Nodes)
        {
            // Throwing instead of skipping: silently dropping a node would change what a batch
            // pipeline does without anybody noticing.
            NodeDescriptor descriptor = context.Registry.Find(nodeDocument.TypeId)
                ?? throw new InvalidDataException(
                    $"Unknown node type '{nodeDocument.TypeId}'. The project may come from a newer version of VisionNodes.");

            Node node = descriptor.Create();
            node.Id = nodeDocument.Id; // internal setter: only Core may restore identities
            RestoreState(node, descriptor, nodeDocument.State, context.ProjectDirectory, context.Warnings);
            switch (node)
            {
                case GroupNode group:
                    BuildGroup(group, nodeDocument.Group
                        ?? throw new InvalidDataException($"Group '{node.Id}' has no content."), context);
                    break;
                case GroupInputNode or GroupOutputNode:
                    (connectionPoint ?? throw new InvalidDataException(
                        $"Node '{node.Id}' is a group connection point outside a group."))(node);
                    break;
            }
            // Set BEFORE the wires are connected: Graph.Connect then checks them with the passed-on types, the
            // same way they were checked when the project was saved.
            node.IsBypassed = nodeDocument.Bypassed;
            node.PreviewOutputId = nodeDocument.Preview; // a view hint: checked by the editor, not here

            graph.AddNode(node);
            context.Positions[node.Id] = new NodePosition(nodeDocument.X, nodeDocument.Y);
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
        return graph;
    }

    private static void BuildGroup(GroupNode group, GroupDocument document, LoadContext context)
    {
        GroupInputNode? inputNode = null;
        GroupOutputNode? outputNode = null;
        // The content first; the connection points get their ports (the group's interface) while it is built.
        Graph inner = BuildGraph(document.Graph, context, node =>
        {
            switch (node)
            {
                case GroupInputNode input when node.Id == document.InputNodeId && inputNode is null:
                    input.Build(document.Inputs.Select(p => new GroupPort(p.Id, p.Name, p.Type)));
                    inputNode = input;
                    break;
                case GroupOutputNode output when node.Id == document.OutputNodeId && outputNode is null:
                    output.Build(document.Outputs.Select(p => new GroupPort(p.Id, p.Name, p.Type)));
                    outputNode = output;
                    break;
                default:
                    throw new InvalidDataException($"Group '{group.Id}' contains a stray connection point '{node.Id}'.");
            }
        });
        group.Build(inner,
            inputNode ?? throw new InvalidDataException($"Group '{group.Id}' has no input connection point."),
            outputNode ?? throw new InvalidDataException($"Group '{group.Id}' has no output connection point."),
            document.Outputs.Select(p => new GroupPort(p.Id, p.Name, p.Type)).ToList());

        foreach (ExposedParameterDocument exposed in document.Exposed)
        {
            Node? owner = group.FindInside(exposed.NodeId);
            if (owner is null || context.Registry.GetDescriptor(owner).FindParameter(exposed.Parameter) is null)
            {
                context.Warnings.Add($"Group '{group.Name}': the exposed parameter '{exposed.Parameter}' no longer exists and was dropped.");
                continue;
            }
            group.Expose(exposed.NodeId, exposed.Parameter);
        }
        context.GroupFrames[group.Id] = document.Graph.Frames.ToList();
    }

    /// <summary>What one load collects across all graph levels.</summary>
    private sealed class LoadContext(NodeRegistry registry, string? projectDirectory)
    {
        public NodeRegistry Registry { get; } = registry;

        public string? ProjectDirectory { get; } = projectDirectory;

        public Dictionary<Guid, NodePosition> Positions { get; } = new();

        public List<string> Warnings { get; } = new();

        public Dictionary<Guid, IReadOnlyList<FrameDocument>> GroupFrames { get; } = new();
    }

    /// <summary>
    /// After an undo / redo, which rebuilds the whole graph from a snapshot: every node that is the same as before -
    /// same id, type, parameters and bypass - keeps its old <see cref="Node.Version"/>, so the evaluation cache still
    /// recognises its results and only what the undo really changed (and what lies below it) is computed again.
    /// </summary>
    /// <remarks>
    /// Safe because the cache checks more than the version: an entry is valid only while every input is wired to the
    /// same output, holding the same result. A changed wire or an upstream parameter still recomputes the nodes below.
    /// State that is not in the file (a Ground truth's current image) is set again through SetParameter before the
    /// next evaluation, which gives that node a new version anyway.
    /// </remarks>
    /// <returns>How many nodes kept their version.</returns>
    public static int KeepUnchangedVersions(Graph restored, Graph previous, NodeRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(restored);
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(registry);

        // Groups included: their content is evaluated node by node (the graph is flattened), so it is compared so too.
        Dictionary<Guid, Node> before = GraphWalk.AllNodes(previous).ToDictionary(node => node.Id);
        int kept = 0;
        foreach (Node node in GraphWalk.AllNodes(restored))
        {
            if (!before.TryGetValue(node.Id, out Node? old) || old.GetType() != node.GetType() || old.IsBypassed != node.IsBypassed)
            {
                continue;
            }
            // The parameters as the file has them: the same JSON = the same node (paths absolute: no project folder).
            NodeDescriptor descriptor = registry.GetDescriptor(node);
            if (CaptureState(node, descriptor, projectDirectory: null).GetRawText()
                != CaptureState(old, descriptor, projectDirectory: null).GetRawText())
            {
                continue;
            }
            node.TakeVersionOf(old);
            kept++;
        }
        return kept;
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

    /// <summary>
    /// A value from the file, checked the way the parameter panel would have: the panel cannot produce an enum value
    /// that does not exist, nor a number outside [Min, Max] - a hand-edited or foreign file can. Nodes rely on what the
    /// panel guarantees (a kernel size of 2 000 000 000 would hang the app or exhaust its memory, a switch over an enum
    /// has no branch for 999), so the file gets the same limits.
    /// </summary>
    /// <exception cref="InvalidDataException">An enum value the parameter does not have.</exception>
    private static object? CheckedValue(Node node, NodeDescriptor descriptor, ParameterDescriptor parameter, object? value,
        List<string> warnings)
    {
        // The enum converter also accepts plain numbers (7), so "the JSON was valid" does not mean "the value exists".
        if (value is not null && parameter.ValueType.IsEnum && !Enum.IsDefined(parameter.ValueType, value))
        {
            throw new InvalidDataException(
                $"Node '{descriptor.DisplayName}' ({node.Id}): '{value}' is not a valid value for '{parameter.Name}'.");
        }
        if (!parameter.IsNumeric || value is null)
        {
            return value;
        }
        double number = Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture);
        double clamped = Math.Clamp(number, parameter.Min, parameter.Max); // the defaults are -inf / +inf: no limit
        if (clamped == number)
        {
            return value;
        }
        warnings.Add($"Node '{descriptor.DisplayName}' ({node.Id}): '{parameter.Name}' = {number.ToString(System.Globalization.CultureInfo.InvariantCulture)} " +
                     $"is outside {parameter.Min.ToString(System.Globalization.CultureInfo.InvariantCulture)}.." +
                     $"{parameter.Max.ToString(System.Globalization.CultureInfo.InvariantCulture)} and was set to the nearest limit.");
        // The cast to object INSIDE each branch: "int : double" would make the whole expression a double again.
        return parameter.ValueType == typeof(int) ? (object)(int)clamped : (object)clamped;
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
            value = CheckedValue(node, descriptor, parameter, value, warnings);
            parameter.SetValue(node, value);
        }
    }
}
