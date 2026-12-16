using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia;
using CommunityToolkit.Mvvm.Input;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.IO;
using VisionNodes.Core.Registry;
using VisionNodes.Core.Serialization;

namespace VisionNodes.App.ViewModels.Editor;

// "partial": the same class, split over two files. Used here for ONE cohesive feature (copy/paste),
// so the main file stays readable - not as a way to hide a class that does too many things.
public partial class EditorViewModel
{
    /// <summary>
    /// The copied fragment as JSON (a GraphDocument with absolute paths). A string, not live nodes:
    /// editing the originals after copying does not change what will be pasted.
    /// In-memory only: pasting into another running instance is not needed, and much simpler without.
    /// </summary>
    private string? _clipboard;

    /// <summary>Last mouse position over the canvas (set by the view); Ctrl+V pastes there.</summary>
    public Point PointerLocation { get; set; } = new(100, 100);

    /// <summary>
    /// A frame or a node the user owns is selected (Output and a group's connection points can be neither copied
    /// nor deleted).
    /// </summary>
    private bool HasEditableSelection() => SelectedItems.Any(item => item is FrameViewModel or NodeViewModel { IsProtected: false });

    /// <summary>
    /// What copy / cut / duplicate take: the selected nodes, the selected frames - and the nodes INSIDE those
    /// frames. A frame is a group: copying it without its content would give an empty box.
    /// </summary>
    private (List<NodeViewModel> Nodes, List<FrameViewModel> Frames) CopySet()
    {
        List<FrameViewModel> frames = SelectedItems.OfType<FrameViewModel>().ToList();
        List<NodeViewModel> nodes = Nodes
            .Where(n => !n.IsProtected && (SelectedItems.Contains(n) || frames.Any(f => f.Contains(n.Location))))
            .ToList();
        return (nodes, frames);
    }

    [RelayCommand(CanExecute = nameof(HasEditableSelection))]
    private void CopySelection()
    {
        (List<NodeViewModel> nodes, List<FrameViewModel> frames) = CopySet();
        _clipboard = CaptureFragment(nodes, frames);
        PasteCommand.NotifyCanExecuteChanged();
        PasteAtMenuLocationCommand.NotifyCanExecuteChanged();
        StatusText = $"Copied {Describe(nodes.Count, frames)}.";
    }

    /// <summary>Copy, then delete exactly what was copied (also the nodes inside a selected frame) - one undo step.</summary>
    [RelayCommand(CanExecute = nameof(HasEditableSelection))]
    private void CutSelection()
    {
        (List<NodeViewModel> nodes, List<FrameViewModel> frames) = CopySet();
        CopySelection();
        Edit("Cut", () => DeleteItems(nodes, frames));
    }

    /// <summary>"2 node(s), 1 frame(s) and 1 comment(s)" - only the kinds that are there (nodes always).</summary>
    private static string Describe(int nodes, IReadOnlyCollection<FrameViewModel> frames)
    {
        int comments = frames.Count(f => f is CommentViewModel);
        List<string> parts = [$"{nodes} node(s)"];
        if (frames.Count > comments)
        {
            parts.Add($"{frames.Count - comments} frame(s)");
        }
        if (comments > 0)
        {
            parts.Add($"{comments} comment(s)");
        }
        return parts.Count == 1 ? parts[0] : string.Join(", ", parts[..^1]) + " and " + parts[^1];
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
        (List<NodeViewModel> nodes, List<FrameViewModel> frames) = CopySet();
        string fragment = CaptureFragment(nodes, frames);
        (double x, double y) = GraphFragments.TopLeft(Deserialize(fragment));
        Edit("Duplicate", () => PasteFragment(fragment, new Point(x + 40, y + 40)));
    }

    /// <summary>Right click on a node or frame: the menu acts on the selection, so make sure the item is in it.</summary>
    public void PrepareContextMenu(CanvasItemViewModel item)
    {
        if (!SelectedItems.Contains(item))
        {
            SelectedItems.Clear();
            SelectedItems.Add(item);
        }

        // An input node gets one extra item at the top of its menu (see BrowseContextInputAsync).
        _contextInput = item is NodeViewModel { Node: LoadImageNode or ImageFolderNode or VideoNode } input ? input : null;
        OnPropertyChanged(nameof(HasContextInput));
        OnPropertyChanged(nameof(ContextInputHeader));
        // ...and a Compare node gets "Open comparison window".
        _contextCompare = item is NodeViewModel { Node: VisionNodes.Core.Nodes.Analysis.CompareNode } compare ? compare : null;
        OnPropertyChanged(nameof(HasContextCompare));
        // "Bypass" with its check mark (computed from the selection, which may just have changed above).
        OnPropertyChanged(nameof(HasContextBypass));
        OnPropertyChanged(nameof(ContextBypassed));
    }

    /// <summary>The input node (Load image / Image folder) the node menu was opened on; null for other nodes.</summary>
    private NodeViewModel? _contextInput;

    /// <summary>The node menu shows "Load image..." / "Choose image folder..." - only on input nodes.</summary>
    public bool HasContextInput => _contextInput is not null;

    public string ContextInputHeader => _contextInput?.Node switch
    {
        ImageFolderNode => "Choose image folder...",
        VideoNode => "Choose video...",
        _ => "Load image..."
    };

    /// <summary>
    /// Node menu "Load image..." / "Choose image folder...": picks the file or folder for the node the menu was
    /// opened on - also when it is not the only Load image node - as ONE named undo step.
    /// </summary>
    [RelayCommand]
    private async Task BrowseContextInputAsync()
    {
        if (_contextInput is not { } node)
        {
            return;
        }
        // The node's path parameter, found through its descriptor: the same one the panel's "..." button edits.
        ParameterDescriptor path = node.Descriptor.Parameters.First(p => p.Kind is ParamKind.FilePath or ParamKind.FolderPath);
        bool isFolder = path.Kind == ParamKind.FolderPath;
        string? selected = isFolder ? await _dialogs.PickFolderAsync()
            : path.Files == FileKind.Video ? await _dialogs.OpenVideoAsync()
            : await _dialogs.OpenImageAsync();

        // Cancelled - or the node is gone while the dialog was open (an undo replaces all node ViewModels).
        if (selected is null || !Nodes.Contains(node))
        {
            return;
        }
        Edit(isFolder ? "Choose image folder" : "Open image", () =>
        {
            path.SetValue(node.Node, selected);
            node.ReloadParameters(); // written behind the panel's back
            RequestRefresh();
        });
    }

    /// <summary>The nodes, the wires between them and the frames, as JSON.</summary>
    private string CaptureFragment(IEnumerable<NodeViewModel> nodes, IEnumerable<FrameViewModel> frames)
    {
        // The DISPLAYED level (the main graph or the content of the open group): the copied nodes are there.
        GraphDocument fragment = GraphFragments.Extract(CaptureLevelDocument(),
            nodes.Select(n => n.Node.Id).ToHashSet(), frames.Select(f => f.Id).ToHashSet());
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

        // Pasted groups bring their inner layout along: positions and frames of the content.
        AdoptLayout(loaded);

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

        // Frames go in front of the first node: they are drawn first, under the nodes.
        var pastedFrames = new List<FrameViewModel>();
        int firstNode = CanvasItems.TakeWhile(item => item is FrameViewModel).Count();
        foreach (FrameDocument frame in loaded.Frames)
        {
            FrameViewModel viewModel = FrameViewModel.FromDocument(frame, FrameResizedCommand);
            CanvasItems.Insert(firstNode++, viewModel);
            pastedFrames.Add(viewModel);
        }

        // The pasted items become the selection, ready to be moved as a group.
        SelectedItems.Clear();
        foreach (CanvasItemViewModel item in pastedFrames.Concat<CanvasItemViewModel>(pasted))
        {
            SelectedItems.Add(item);
        }
        StatusText = $"Pasted {Describe(pasted.Count, pastedFrames)}.";
        RequestRefresh();
    }
}
