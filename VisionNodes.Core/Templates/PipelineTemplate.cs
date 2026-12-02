using VisionNodes.Core.Serialization;

namespace VisionNodes.Core.Templates;

/// <summary>
/// A reusable piece of pipeline: nodes with their parameters and the wires between them - but no files
/// (paths to images or folders are left out). Inserted into a project, it lands inside a frame named after it.
/// </summary>
/// <param name="Name">Shown in the menus and as the frame's title. Unique (ignoring case) among the user's templates.</param>
/// <param name="Description">One or two sentences: what it does, what to connect.</param>
/// <param name="Graph">
/// The nodes and wires as a graph FRAGMENT (like the copy/paste clipboard), positions relative to its top-left
/// corner (0, 0). Frames are not part of it: inserting creates one frame around everything.
/// </param>
/// <param name="Width">
/// The width the nodes took on the canvas when the template was saved (the view measured it) - used to size
/// the frame on insertion. 0 = unknown, estimated from the positions.
/// </param>
/// <param name="Height">Like <paramref name="Width"/>.</param>
public sealed record PipelineTemplate(string Name, string Description, GraphDocument Graph, double Width, double Height)
{
    /// <summary>Shipped with the application: read-only (cannot be renamed, replaced or deleted).</summary>
    public bool IsBuiltIn { get; init; }

    /// <summary>How many nodes the template inserts.</summary>
    public int NodeCount => Graph.Nodes.Count;
}

/// <summary>
/// The JSON file of one user template (*.vntemplate). A class with init properties, like GraphDocument: the
/// serializer fills it, and a missing property in an older file simply keeps its default.
/// </summary>
public sealed class TemplateDocument
{
    public const int CurrentFormatVersion = 1;

    public int FormatVersion { get; init; } = CurrentFormatVersion;

    public string Name { get; init; } = "";

    public string Description { get; init; } = "";

    public double Width { get; init; }

    public double Height { get; init; }

    public GraphDocument Graph { get; init; } = new();

    public static TemplateDocument From(PipelineTemplate template) => new()
    {
        Name = template.Name,
        Description = template.Description,
        Width = template.Width,
        Height = template.Height,
        Graph = template.Graph
    };

    public PipelineTemplate ToTemplate() => new(Name, Description, Graph, Width, Height);
}
