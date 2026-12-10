using System.Text.Json;
using System.Text.Json.Nodes;
using VisionNodes.Core.Groups;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.IO;
using VisionNodes.Core.Registry;
using VisionNodes.Core.Serialization;

namespace VisionNodes.Core.Templates;

/// <summary>Turns a selection of a project into a <see cref="PipelineTemplate"/>.</summary>
public static class TemplateFactory
{
    /// <summary>Longest allowed template name (menus, frame titles and file names stay readable).</summary>
    public const int MaxNameLength = 60;

    /// <summary>
    /// Creates a template from the nodes <paramref name="nodeIds"/> of <paramref name="project"/>: those nodes,
    /// their parameters and the wires between them, moved so that the top-left node is at (0, 0).
    /// </summary>
    /// <remarks>
    /// <para>Left out on purpose:</para>
    /// <list type="bullet">
    /// <item>FILE and FOLDER paths (parameters of kind FilePath / FolderPath): a template is a recipe, not
    /// someone's data - and an absolute path from one computer means nothing on another. The node stays,
    /// with its other parameters; it just has no file yet.</item>
    /// <item>The Output node: a project has exactly one, a template must not bring a second.</item>
    /// <item>Frames: inserting puts everything into ONE new frame named after the template.</item>
    /// </list>
    /// </remarks>
    /// <exception cref="ArgumentException">An empty name, or no node left to put into the template.</exception>
    public static PipelineTemplate Create(string name, string description, GraphDocument project,
        IReadOnlySet<Guid> nodeIds, NodeRegistry registry, double width = 0, double height = 0)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(nodeIds);
        ArgumentNullException.ThrowIfNull(registry);
        string cleanName = CleanName(name);

        HashSet<Guid> kept = project.Nodes
            // Neither the Output node nor a group's connection points (they exist only inside their group).
            .Where(n => nodeIds.Contains(n.Id) && registry.Find(n.TypeId)?.NodeType is var type
                        && type != typeof(OutputNode) && type != typeof(GroupInputNode) && type != typeof(GroupOutputNode))
            .Select(n => n.Id)
            .ToHashSet();
        if (kept.Count == 0)
        {
            throw new ArgumentException("Select at least one node (the Output node cannot be part of a template).", nameof(nodeIds));
        }

        GraphDocument fragment = GraphFragments.Extract(project, kept); // the wires between them, no frames
        GraphDocument withoutFiles = WithoutFiles(fragment, registry);
        (double left, double top) = GraphFragments.TopLeft(withoutFiles);
        GraphDocument atOrigin = GraphFragments.WithNewIds(withoutFiles, -left, -top);

        return new PipelineTemplate(cleanName, description.Trim(), atOrigin, Math.Max(0, width), Math.Max(0, height));
    }

    /// <summary>
    /// A trimmed, valid template name; throws <see cref="ArgumentException"/> for an empty or too long one.
    /// </summary>
    public static string CleanName(string? name)
    {
        string clean = (name ?? "").Trim();
        if (clean.Length == 0)
        {
            throw new ArgumentException("A template needs a name.", nameof(name));
        }
        if (clean.Length > MaxNameLength)
        {
            throw new ArgumentException($"The name is too long (at most {MaxNameLength} characters).", nameof(name));
        }
        return clean;
    }

    /// <summary>
    /// The same fragment with every file / folder parameter removed from the node states. A removed parameter
    /// simply keeps its default (no file) when the node is created again.
    /// </summary>
    public static GraphDocument WithoutFiles(GraphDocument fragment, NodeRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(fragment);
        ArgumentNullException.ThrowIfNull(registry);

        return new GraphDocument
        {
            Nodes = fragment.Nodes.Select(node => new NodeDocument
            {
                Id = node.Id,
                TypeId = node.TypeId,
                X = node.X,
                Y = node.Y,
                Bypassed = node.Bypassed,
                Preview = node.Preview,
                State = StripPaths(node.State, registry.Find(node.TypeId)),
                // Inside groups too: a template must not carry paths, however deep they are.
                Group = node.Group is { } group
                    ? new GroupDocument
                    {
                        Inputs = group.Inputs,
                        Outputs = group.Outputs,
                        InputNodeId = group.InputNodeId,
                        OutputNodeId = group.OutputNodeId,
                        Graph = WithoutFiles(group.Graph, registry),
                        Exposed = group.Exposed
                    }
                    : null
            }).ToList(),
            Connections = fragment.Connections.ToList(),
            Frames = fragment.Frames.ToList()
        };
    }

    private static JsonElement StripPaths(JsonElement state, NodeDescriptor? descriptor)
    {
        // Unknown node type or no object: nothing we could recognise as a path - keep it as it is.
        if (descriptor is null || state.ValueKind != JsonValueKind.Object)
        {
            return state;
        }
        // JsonElement is read-only; JsonObject (System.Text.Json.Nodes) is its editable counterpart.
        var editable = JsonNode.Parse(state.GetRawText())!.AsObject();
        foreach (string key in editable.Select(property => property.Key).ToList())
        {
            if (descriptor.FindParameter(key)?.Kind is ParamKind.FilePath or ParamKind.FolderPath)
            {
                editable.Remove(key);
            }
        }
        return JsonSerializer.SerializeToElement(editable);
    }
}
