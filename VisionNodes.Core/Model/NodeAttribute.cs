namespace VisionNodes.Core.Model;

/// <summary>
/// Marks a <see cref="Node"/> class as available in the editor palette and in project files.
/// Usage: <c>[Node("filter.gaussian-blur", "Gaussian blur", Category = "Filters")]</c>
/// </summary>
/// <remarks>
/// Read by <c>NodeRegistry</c>. Not inherited: a class derived from a node class does not silently take over its
/// Id - two classes with one id would make project files ambiguous.
/// </remarks>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class NodeAttribute : Attribute
{
    public NodeAttribute(string typeId, string displayName)
    {
        Id = typeId;
        DisplayName = displayName;
    }

    /// <summary>
    /// Stable identifier stored in project files, e.g. "filter.gaussian-blur".
    /// Never change it once projects exist; rename <see cref="DisplayName"/> instead.
    /// </summary>
    /// <remarks>
    /// Named "Id", not "TypeId": System.Attribute already has a virtual <c>object TypeId</c>, which a second
    /// TypeId would hide.
    /// </remarks>
    public string Id { get; }

    /// <summary>Name shown in the palette and on the node header.</summary>
    public string DisplayName { get; }

    /// <summary>Palette group; "/" creates nested groups, e.g. "Morphology/Basic".</summary>
    public string Category { get; set; } = "Other";

    /// <summary>Tooltip text.</summary>
    public string? Description { get; set; }

    /// <summary>
    /// Not offered for adding (palette, canvas menu, quick add). For nodes the editor creates itself:
    /// a group and its input / output connection points. They still have a descriptor (name, help page,
    /// parameters), because the editor and the project file treat them like any other node.
    /// </summary>
    public bool Hidden { get; set; }

    /// <summary>
    /// Works, but not reliably yet (may be slow, may misbehave, may change): the editor marks it in the palette, quick
    /// add and on the node, and its help page starts with a box saying why (a contract test checks that).
    /// </summary>
    public bool Experimental { get; set; }

    /// <summary>
    /// The node's ports are not fixed: each node declares its own (a Python node by its Signature). The ports a new
    /// node gets are only a starting point, so the help page does not list them as if they were the node's.
    /// </summary>
    public bool ConfigurablePorts { get; set; }
}
