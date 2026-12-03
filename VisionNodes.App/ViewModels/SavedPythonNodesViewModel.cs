using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using VisionNodes.App.Services;
using VisionNodes.Core.Nodes.Scripting;
using VisionNodes.Core.Registry;

namespace VisionNodes.App.ViewModels;

/// <summary>
/// The user's saved Python nodes as the app shows them: the list in their folder (<see cref="PythonNodeLibrary"/>)
/// and the palette's "My Python nodes" sub-list under Scripting, kept in step with it.
/// </summary>
/// <remarks>
/// One object shared by the palette (MainViewModel), the editor (Save as Python node) and the "My Python nodes"
/// window - whoever changes the folder calls <see cref="Reload"/>, and the palette follows: its sub-list is an
/// ObservableCollection, the TreeView redraws it by itself.
/// </remarks>
public sealed class SavedPythonNodesViewModel
{
    private readonly NodeDescriptor _python;
    private readonly ObservableCollection<object> _paletteItems = new();

    public SavedPythonNodesViewModel(PythonNodeLibrary library, NodeRegistry registry)
    {
        Library = library;
        _python = registry.GetDescriptorOf<PythonNode>();
        PaletteCategory = new PaletteCategoryViewModel(PaletteItemViewModel.SavedPythonNodesCategory, _paletteItems);
        Reload();
    }

    public PythonNodeLibrary Library { get; }

    /// <summary>The palette category the sub-list belongs into (the Python node's, "Scripting").</summary>
    public string ParentCategory => _python.Category;

    /// <summary>The nested palette group with one entry per saved node.</summary>
    public PaletteCategoryViewModel PaletteCategory { get; }

    /// <summary>The palette entries of the saved nodes (quick add lists them too).</summary>
    public IEnumerable<PaletteItemViewModel> PaletteItems => _paletteItems.Cast<PaletteItemViewModel>();

    /// <summary>The saved nodes, by name, as last read.</summary>
    public IReadOnlyList<SavedPythonNode> Nodes { get; private set; } = [];

    /// <summary>Reads the folder again and rebuilds the palette's sub-list. Unreadable files go to the log.</summary>
    public void Reload()
    {
        var warnings = new List<string>();
        try
        {
            Nodes = Library.LoadAll(warnings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The folder itself cannot be listed: the palette simply shows none, the reason is in the log.
            Nodes = [];
            warnings.Add(ex.Message);
        }
        foreach (string warning in warnings)
        {
            AppLog.Warning($"Saved Python node skipped: {warning}");
        }

        _paletteItems.Clear();
        foreach (SavedPythonNode node in Nodes)
        {
            _paletteItems.Add(new PaletteItemViewModel(_python, node));
        }
    }
}
