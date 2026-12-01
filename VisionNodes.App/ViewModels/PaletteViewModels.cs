using System.Collections.Generic;
using System.Linq;
using VisionNodes.Core.Model;
using VisionNodes.Core.Registry;

namespace VisionNodes.App.ViewModels;

/// <summary>One node type in the palette, with the types of its ports for the coloured dots.</summary>
public sealed class PaletteItemViewModel
{
    public PaletteItemViewModel(NodeDescriptor descriptor)
    {
        Descriptor = descriptor;

        // Ports belong to node INSTANCES (declared in the constructor), not to the descriptor,
        // so one throwaway instance is created to look at them. Done once, at startup.
        Node sample = descriptor.Create();
        InputTypes = sample.Inputs.Select(p => p.Type.ToString()).ToList();
        OutputTypes = sample.Outputs.Select(p => p.Type.ToString()).ToList();
    }

    public NodeDescriptor Descriptor { get; }

    public string DisplayName => Descriptor.DisplayName;

    public string? Description => Descriptor.Description;

    /// <summary>Port type names ("Image", "BinaryMask"...): the view colours a dot per entry.</summary>
    public IReadOnlyList<string> InputTypes { get; }

    public IReadOnlyList<string> OutputTypes { get; }
}

/// <summary>A collapsible group of palette entries.</summary>
public sealed class PaletteCategoryViewModel(string name, IReadOnlyList<PaletteItemViewModel> items)
{
    public string Name { get; } = name;

    public IReadOnlyList<PaletteItemViewModel> Items { get; } = items;
}
