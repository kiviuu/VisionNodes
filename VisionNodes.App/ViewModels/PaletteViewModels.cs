using System.Collections.Generic;
using System.Linq;
using VisionNodes.App.Controls;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.Scripting;
using VisionNodes.Core.Registry;

namespace VisionNodes.App.ViewModels;

/// <summary>One port dot in the palette: its colours (types) and a tooltip explaining them.</summary>
public sealed record PalettePortViewModel(IReadOnlyList<string> Types, string ToolTip);

/// <summary>
/// One entry of the palette, with dots for its inputs (left) and outputs (right): a node type, or one of the user's
/// saved Python nodes (<paramref name="saved"/>; its <see cref="Descriptor"/> is then the Python node's - help, F1).
/// </summary>
public sealed class PaletteItemViewModel
{
    public PaletteItemViewModel(NodeDescriptor descriptor, SavedPythonNode? saved = null)
    {
        Descriptor = descriptor;
        Saved = saved;

        // Ports belong to node INSTANCES (declared in the constructor), not to the descriptor,
        // so one throwaway instance is created to look at them. Done once, at startup.
        // A saved Python node: its own ports (its signature), not those of a new, empty Python node.
        Node sample = Create();
        Sample = sample;

        // Inputs: every type they ACCEPT - the same split circles as on the canvas.
        Inputs = sample.Inputs
            .Select(p => Port(p.Type.AcceptedTypes(), $"{p.DisplayName}: accepts {PortTypeStyle.List(p.Type.AcceptedTypes(), ", ")}"))
            .ToList();

        // Outputs: every type they CAN give. Fixed outputs have one; an output that follows its input
        // (Gaussian blur) has several - which one depends on what gets connected.
        Outputs = sample.Outputs
            .Select(p =>
            {
                IReadOnlyList<PortType> possible = sample.GetPossibleTypes(p);
                string text = p.TypeSources.Count switch
                {
                    0 => $"{p.DisplayName}: {PortTypeStyle.DisplayName(p.Type)}",
                    1 => $"{p.DisplayName}: {PortTypeStyle.List(possible, " or ")} (same kind as the input)",
                    _ => $"{p.DisplayName}: {PortTypeStyle.List(possible, " or ")} (the more general of the inputs)"
                };
                return Port(possible, text);
            })
            .ToList();
    }

    public NodeDescriptor Descriptor { get; }

    /// <summary>The user's saved Python node this entry inserts; null for an ordinary node type.</summary>
    public SavedPythonNode? Saved { get; }

    public string DisplayName => Saved?.Name ?? Descriptor.DisplayName;

    public string Category => Descriptor.Category;

    /// <summary>
    /// The throwaway instance the dots were made from - its ports tell quick add whether a dragged wire fits
    /// this node. Never added to a graph, never evaluated.
    /// </summary>
    public Node Sample { get; }

    public string? Description => Saved switch
    {
        null => Descriptor.Description,
        { Description.Length: > 0 } saved => saved.Description,
        _ => "Your own Python node (Tools > My Python nodes)."
    };

    /// <summary>A NEW node for the canvas: of the type, or a copy of the saved Python node.</summary>
    public Node Create() => Saved?.CreateNode() ?? Descriptor.Create();

    public IReadOnlyList<PalettePortViewModel> Inputs { get; }

    public IReadOnlyList<PalettePortViewModel> Outputs { get; }

    private static PalettePortViewModel Port(IEnumerable<PortType> types, string toolTip) =>
        new(types.Select(t => t.ToString()).ToList(), toolTip);
}

/// <summary>
/// A collapsible group of palette entries. Items: <see cref="PaletteItemViewModel"/>s and, nested, other categories
/// (Scripting > My Python nodes). An ObservableCollection passed in keeps the tree up to date when it changes.
/// </summary>
public sealed class PaletteCategoryViewModel(string name, IReadOnlyList<object> items)
{
    public string Name { get; } = name;

    public IReadOnlyList<object> Items { get; } = items;
}
