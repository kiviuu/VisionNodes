using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Avalonia;
using CommunityToolkit.Mvvm.Input;
using VisionNodes.Core.Model;
using VisionNodes.Core.Serialization;

namespace VisionNodes.App.ViewModels.Editor;

// "partial": the same class, split over two files. Used here for ONE cohesive feature (copy/paste),
// so the main file stays readable - not as a way to hide a class that does too many things.
public partial class EditorViewModel
{
    /// <summary>
    /// The copied fragment as JSON (a GraphDocument with absolute paths). A string, not live nodes:
    /// editing the originals after copying does not change what will be pasted.
    /// In-memory only (SmartExchanger used the system clipboard, which also allows pasting into another
    /// running instance - not needed here, and much simpler without).
    /// </summary>
    private string? _clipboard;

    /// <summary>Last mouse position over the canvas (set by the view); Ctrl+V pastes there.</summary>
    public Point PointerLocation { get; set; } = new(100, 100);

    /// <summary>Something besides the Output node is selected (Output can be neither copied nor deleted).</summary>
    private bool HasEditableSelection() => SelectedNodes.Any(n => !n.IsOutput);

    [RelayCommand(CanExecute = nameof(HasEditableSelection))]
    private void CopySelection()
    {
        _clipboard = CaptureSelectionFragment();
        PasteCommand.NotifyCanExecuteChanged();
        PasteAtMenuLocationCommand.NotifyCanExecuteChanged();
        StatusText = $"Copied {SelectedNodes.Count(n => !n.IsOutput)} node(s).";
    }

    [RelayCommand(CanExecute = nameof(HasEditableSelection))]
    private void CutSelection()
    {
        CopySelection();
        DeleteSelection(); // an Edit of its own ("Delete"), so Ctrl+Z restores the nodes
    }

    private bool CanPaste() => _clipboard is not null;

    /// <summary>Ctrl+V / Edit menu: paste with the fragment's top-left corner at the mouse position.</summary>
    [RelayCommand(CanExecute = nameof(CanPaste))]
    private void Paste() => Edit("Paste", () => PasteFragment(_clipboard!, PointerLocation));

    /// <summary>Canvas context menu: paste where the menu was opened.</summary>
    [RelayCommand(CanExecute = nameof(CanPaste))]
    private void PasteAtMenuLocation() => Edit("Paste", () => PasteFragment(_clipboard!, MenuLocation));

    /// <summary>Ctrl+D: copy and paste in one go, slightly offset, without touching the clipboard.</summary>
    [RelayCommand(CanExecute = nameof(HasEditableSelection))]
    private void DuplicateSelection()
    {
        string fragment = CaptureSelectionFragment()!;
        (double x, double y) = GraphFragments.TopLeft(Deserialize(fragment));
        Edit("Duplicate", () => PasteFragment(fragment, new Point(x + 40, y + 40)));
    }

    /// <summary>Right click on a node: the menu acts on the selection, so make sure the node is in it.</summary>
    public void PrepareNodeContextMenu(NodeViewModel node)
    {
        if (!SelectedItems.Contains(node))
        {
            SelectedItems.Clear();
            SelectedItems.Add(node);
        }
    }

    /// <summary>The selected nodes (without Output) and the wires between them, as JSON.</summary>
    private string? CaptureSelectionFragment()
    {
        HashSet<Guid> ids = SelectedNodes.Where(n => !n.IsOutput).Select(n => n.Node.Id).ToHashSet();
        if (ids.Count == 0)
        {
            return null;
        }
        GraphDocument fragment = GraphFragments.Extract(CaptureDocument(projectDirectory: null), ids);
        return JsonSerializer.Serialize(fragment, GraphJsonOptions.Instance);
    }

    private static GraphDocument Deserialize(string json) =>
        JsonSerializer.Deserialize<GraphDocument>(json, GraphJsonOptions.Instance)!;

    /// <summary>
    /// Adds a copy of the fragment with its top-left corner at <paramref name="topLeft"/> and selects it.
    /// </summary>
    private void PasteFragment(string fragmentJson, Point topLeft)
    {
        GraphDocument fragment = Deserialize(fragmentJson);
        (double anchorX, double anchorY) = GraphFragments.TopLeft(fragment);

        // Fresh ids (the same fragment may be pasted many times), positions moved to the target.
        GraphDocument copy = GraphFragments.WithNewIds(fragment, topLeft.X - anchorX, topLeft.Y - anchorY);

        // The normal loader builds the nodes (parameters included) and validates everything. It puts them
        // into a temporary graph; the node objects are then moved into ours - a node does not belong
        // to a graph, so it can simply be added to another one.
        GraphLoadResult loaded = GraphSerializer.FromDocument(copy, _registry, projectDirectory: null);

        var pasted = new List<NodeViewModel>();
        foreach (Node node in loaded.Graph.Nodes)
        {
            _graph.AddNode(node);
            NodePosition position = loaded.Positions[node.Id];
            NodeViewModel viewModel = CreateNodeViewModel(node, new Point(position.X, position.Y));
            CanvasItems.Add(viewModel);
            pasted.Add(viewModel);
        }

        // Wires inside the fragment were valid in the original graph, so they are valid here too;
        // they still go through Graph.Connect like every other connection.
        Dictionary<Guid, NodeViewModel> byId = pasted.ToDictionary(n => n.Node.Id);
        foreach (Connection c in loaded.Graph.Connections)
        {
            ConnectResult result = _graph.Connect(c.SourceNodeId, c.SourcePortId, c.TargetNodeId, c.TargetPortId);
            if (result.IsSuccess)
            {
                Connections.Add(new ConnectionViewModel(
                    byId[c.SourceNodeId].Outputs.First(p => p.Port.Id == c.SourcePortId),
                    byId[c.TargetNodeId].Inputs.First(p => p.Port.Id == c.TargetPortId),
                    result.Connection!));
            }
        }
        RefreshConnectors();

        // The pasted nodes become the selection, ready to be moved as a group.
        SelectedItems.Clear();
        foreach (NodeViewModel node in pasted)
        {
            SelectedItems.Add(node);
        }
        StatusText = $"Pasted {pasted.Count} node(s).";
        RequestRefresh();
    }
}
