using System.Collections.Generic;
using System.Linq;
using VisionNodes.App.Controls;
using VisionNodes.Core.Model;
using VisionNodes.Core.Registry;

namespace VisionNodes.App.ViewModels;

/// <summary>One port dot in the palette: its colours (types) and a tooltip explaining them.</summary>
public sealed record PalettePortViewModel(IReadOnlyList<string> Types, string ToolTip);

/// <summary>One node type in the palette, with dots for its inputs (left) and outputs (right).</summary>
public sealed class PaletteItemViewModel
{
    public PaletteItemViewModel(NodeDescriptor descriptor)
    {
        Descriptor = descriptor;

        // Ports belong to node INSTANCES (declared in the constructor), not to the descriptor,
        // so one throwaway instance is created to look at them. Done once, at startup.
        Node sample = descriptor.Create();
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

    public string DisplayName => Descriptor.DisplayName;

    public string Category => Descriptor.Category;

    /// <summary>
    /// The throwaway instance the dots were made from - its ports tell quick add whether a dragged wire fits
    /// this node. Never added to a graph, never evaluated.
    /// </summary>
    public Node Sample { get; }

    public string? Description => Descriptor.Description;

    public IReadOnlyList<PalettePortViewModel> Inputs { get; }

    public IReadOnlyList<PalettePortViewModel> Outputs { get; }

    private static PalettePortViewModel Port(IEnumerable<PortType> types, string toolTip) =>
        new(types.Select(t => t.ToString()).ToList(), toolTip);
}

/// <summary>A collapsible group of palette entries.</summary>
public sealed class PaletteCategoryViewModel(string name, IReadOnlyList<PaletteItemViewModel> items)
{
    public string Name { get; } = name;

    public IReadOnlyList<PaletteItemViewModel> Items { get; } = items;
}
