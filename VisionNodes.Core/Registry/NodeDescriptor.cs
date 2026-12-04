using VisionNodes.Core.Model;

namespace VisionNodes.Core.Registry;

/// <summary>Metadata of one node type plus a way to create it. One per registered class.</summary>
public sealed class NodeDescriptor
{
    internal NodeDescriptor(Type nodeType, NodeAttribute attribute, IReadOnlyList<ParameterDescriptor> parameters,
        PickDescriptor? pick)
    {
        NodeType = nodeType;
        TypeId = attribute.Id;
        DisplayName = attribute.DisplayName;
        Category = attribute.Category;
        Description = attribute.Description;
        IsHidden = attribute.Hidden;
        IsExperimental = attribute.Experimental;
        HasConfigurablePorts = attribute.ConfigurablePorts;
        Parameters = parameters;
        Pick = pick;
    }

    public Type NodeType { get; }

    public string TypeId { get; }

    public string DisplayName { get; }

    public string Category { get; }

    public string? Description { get; }

    /// <summary>Created only by the editor (groups and their connection points), never offered for adding.</summary>
    public bool IsHidden { get; }

    /// <summary>Not reliable yet (see <see cref="NodeAttribute.Experimental"/>): marked as such in the editor.</summary>
    public bool IsExperimental { get; }

    /// <summary>Each node declares its own ports (see <see cref="NodeAttribute.ConfigurablePorts"/>).</summary>
    public bool HasConfigurablePorts { get; }

    /// <summary>Parameters in declaration order (the order of the UI panel).</summary>
    public IReadOnlyList<ParameterDescriptor> Parameters { get; }

    /// <summary>
    /// Parameters that can be set by clicking / dragging on the input image ([PickOnImage]); null for most nodes.
    /// </summary>
    public PickDescriptor? Pick { get; }

    /// <summary>Creates a new node with default parameters and a fresh id.</summary>
    /// <remarks>
    /// Activator.CreateInstance calls the public parameterless constructor through reflection.
    /// If that constructor throws, the exception arrives wrapped in TargetInvocationException;
    /// that only happens for a bug in the node class, so it is not unwrapped here.
    /// </remarks>
    public Node Create() => (Node)Activator.CreateInstance(NodeType)!;

    public ParameterDescriptor? FindParameter(string name) =>
        Parameters.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
}
