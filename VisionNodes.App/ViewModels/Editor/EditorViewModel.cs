using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VisionNodes.App.Imaging;
using VisionNodes.App.Services;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.IO;
using VisionNodes.Core.Registry;

namespace VisionNodes.App.ViewModels.Editor;

/// <summary>
/// The node editor: keeps the Core <see cref="Graph"/> and the canvas ViewModels in sync and
/// re-evaluates the graph after every change.
/// </summary>
/// <remarks>
/// <para>
/// Rule: every edit goes to the Core graph FIRST, and the ViewModels follow only if Core accepted it.
/// The graph validates (types, one wire per input, no cycles), the ViewModels just mirror the result.
/// </para>
/// <para>No Nodify types here: the view (EditorView.axaml) is the only place that knows the canvas library.</para>
/// </remarks>
public partial class EditorViewModel : ViewModelBase
{
    private readonly NodeRegistry _registry;
    private readonly IFileDialogService _dialogs;
    private readonly Graph _graph = new();
    private readonly EvaluationSession _session = new(thumbnailSize: 160);
    private readonly NodeViewModel _outputNode;
    private bool _refreshQueued;

    public EditorViewModel(NodeRegistry registry, IFileDialogService dialogs)
    {
        _registry = registry;
        _dialogs = dialogs;
        PendingConnection = new PendingConnectionViewModel(this);
        SelectedNodes.CollectionChanged += OnSelectedNodesChanged;
        AddNodeMenu = BuildAddNodeMenu(registry);

        // Starting graph: Load image -> Output, already wired, so opening an image shows it at once.
        NodeViewModel load = AddNode(new LoadImageNode(), new Point(60, 120));
        _outputNode = AddNode(new OutputNode(), new Point(480, 120));
        Connect(load.Outputs[0], _outputNode.Inputs[0]);
        SelectedNodes.Clear(); // start with nothing selected -> the preview shows the Output
    }

    /// <summary>Nodes on the canvas (Nodify's ItemsSource).</summary>
    public ObservableCollection<NodeViewModel> Nodes { get; } = new();

    /// <summary>Wires on the canvas (Nodify's Connections).</summary>
    public ObservableCollection<ConnectionViewModel> Connections { get; } = new();

    /// <summary>
    /// The editor's selection, bound to Nodify's SelectedItems. Avalonia keeps a bound SelectedItems
    /// collection and the control's selection model in sync in BOTH directions: clicking a node adds
    /// it here, and Clear() + Add() here selects exactly that node on the canvas.
    /// </summary>
    public ObservableCollection<NodeViewModel> SelectedNodes { get; } = new();

    public PendingConnectionViewModel PendingConnection { get; }

    /// <summary>Right-click menu: node types grouped by category.</summary>
    public IReadOnlyList<MenuItemViewModel> AddNodeMenu { get; }

    /// <summary>Canvas position where the context menu was opened (set by the view).</summary>
    public Point MenuLocation { get; set; }

    [ObservableProperty]
    public partial Point ViewportLocation { get; set; }

    [ObservableProperty]
    public partial double ViewportZoom { get; set; } = 1;

    /// <summary>The node whose parameters are shown; null = nothing selected (preview shows the Output).</summary>
    [ObservableProperty]
    public partial NodeViewModel? SelectedNode { get; set; }

    [ObservableProperty]
    public partial Bitmap? Preview { get; set; }

    [ObservableProperty]
    public partial string StatusText { get; set; } = "Open an image to start.";

    // ---- adding nodes ----

    /// <summary>Adds a node in the visible part of the canvas (palette button / double-click).</summary>
    public NodeViewModel AddNode(NodeDescriptor descriptor)
    {
        // Cascade new nodes a little, so several added in a row do not hide each other.
        double offset = 40 + 30 * (Nodes.Count % 8);
        return AddNode(descriptor.Create(), ViewportLocation + new Point(offset + 200, offset));
    }

    /// <summary>Context menu: adds the node exactly where the user right-clicked.</summary>
    [RelayCommand]
    private void AddNodeAtMenuLocation(NodeDescriptor descriptor) => AddNode(descriptor.Create(), MenuLocation);

    /// <summary>"Open image": reuse the selected Load node, or the first empty one, or create a new one.</summary>
    public void OpenImage(string path)
    {
        NodeViewModel loadNode = SelectedNode?.Node is LoadImageNode
            ? SelectedNode
            : Nodes.FirstOrDefault(n => n.Node is LoadImageNode { FilePath: null })
              ?? AddNode(new LoadImageNode(), ViewportLocation + new Point(60, 80));

        ((LoadImageNode)loadNode.Node).FilePath = path;
        loadNode.ReloadParameters(); // the path was set behind the panel's back
        RequestRefresh();
    }

    private NodeViewModel AddNode(Node node, Point location)
    {
        _graph.AddNode(node);
        var viewModel = new NodeViewModel(node, _registry.GetDescriptor(node), location, _dialogs, RequestRefresh);
        Nodes.Add(viewModel);

        // Select ONLY the new node. (Before, the previous selection stayed and the new node was added
        // to it, so a later move or delete unexpectedly affected several nodes.)
        SelectedNodes.Clear();
        SelectedNodes.Add(viewModel);

        RequestRefresh();
        return viewModel;
    }

    /// <summary>
    /// One submenu per category, one entry per node type. Every entry runs the same command with its
    /// NodeDescriptor as the parameter. (Instance method: it needs the generated command property.)
    /// </summary>
    private IReadOnlyList<MenuItemViewModel> BuildAddNodeMenu(NodeRegistry registry) =>
        registry.Nodes
            .Where(d => d.NodeType != typeof(OutputNode)) // exactly one Output, created by the editor
            .GroupBy(d => d.Category)                     // registry order is already by category, name
            .Select(category => new MenuItemViewModel(category.Key,
                category.Select(d => new MenuItemViewModel(d.DisplayName,
                    command: AddNodeAtMenuLocationCommand, commandParameter: d)).ToList()))
            .ToList();

    // ---- connecting ----

    /// <summary>Called when a wire is dropped on a connector (see PendingConnectionViewModel).</summary>
    public void Connect(ConnectorViewModel first, ConnectorViewModel second)
    {
        // The user may drag in either direction: from an output to an input or the other way round.
        if (first.IsInput == second.IsInput)
        {
            StatusText = "Connect an output to an input.";
            return;
        }
        (ConnectorViewModel output, ConnectorViewModel input) = first.IsInput ? (second, first) : (first, second);

        // Core decides. replaceExisting: dropping on an occupied input replaces its old wire.
        ConnectResult result = _graph.Connect(output.Node.Node.Id, output.Port.Id, input.Node.Node.Id, input.Port.Id,
            replaceExisting: true);
        if (!result.IsSuccess)
        {
            StatusText = result.Message ?? "Connection rejected.";
            return;
        }

        if (result.Replaced is { } replaced)
        {
            RemoveConnectionViewModels(c => c.Model == replaced);
        }
        Connections.Add(new ConnectionViewModel(output, input, result.Connection!));
        UpdateConnectedFlags();
        RequestRefresh();
    }

    /// <summary>
    /// A wire is being dragged from <paramref name="source"/>: grey out every connector that could not
    /// accept it. Uses exactly the same Core check as the real connection (Graph.CanConnect), so what
    /// looks connectable IS connectable.
    /// </summary>
    public void BeginConnectionDrag(ConnectorViewModel source)
    {
        foreach (ConnectorViewModel connector in AllConnectors())
        {
            connector.IsDimmed = connector != source && !CanConnect(source, connector);
        }
    }

    public void EndConnectionDrag()
    {
        foreach (ConnectorViewModel connector in AllConnectors())
        {
            connector.IsDimmed = false;
        }
    }

    private bool CanConnect(ConnectorViewModel a, ConnectorViewModel b)
    {
        if (a.IsInput == b.IsInput)
        {
            return false;
        }
        (ConnectorViewModel output, ConnectorViewModel input) = a.IsInput ? (b, a) : (a, b);
        return _graph.CanConnect(output.Node.Node.Id, output.Port.Id, input.Node.Node.Id, input.Port.Id,
            replaceExisting: true).IsSuccess;
    }

    /// <summary>Alt+click on a connector (Nodify's DisconnectConnectorCommand): remove its wires.</summary>
    [RelayCommand]
    private void DisconnectConnector(ConnectorViewModel? connector)
    {
        if (connector is null)
        {
            return;
        }
        foreach (ConnectionViewModel connection in Connections.Where(c => c.Source == connector || c.Target == connector).ToList())
        {
            _graph.Disconnect(connection.Model);
            Connections.Remove(connection);
        }
        UpdateConnectedFlags();
        RequestRefresh();
    }

    // ---- deleting ----

    [RelayCommand]
    private void DeleteSelection()
    {
        List<NodeViewModel> toDelete = SelectedNodes.Where(n => !n.IsOutput).ToList(); // Output stays
        if (toDelete.Count < SelectedNodes.Count)
        {
            StatusText = "The Output node cannot be deleted.";
        }

        foreach (NodeViewModel node in toDelete)
        {
            _graph.RemoveNode(node.Node.Id); // Core removes the node's connections too...
            RemoveConnectionViewModels(c => c.Source.Node == node || c.Target.Node == node); // ...and so do we
            SelectedNodes.Remove(node);
            Nodes.Remove(node);
            node.Dispose();
        }
        UpdateConnectedFlags();
        RequestRefresh();
    }

    // ---- helpers ----

    private IEnumerable<ConnectorViewModel> AllConnectors() => Nodes.SelectMany(n => n.Inputs.Concat(n.Outputs));

    private void RemoveConnectionViewModels(Func<ConnectionViewModel, bool> predicate)
    {
        foreach (ConnectionViewModel connection in Connections.Where(predicate).ToList())
        {
            Connections.Remove(connection);
        }
    }

    /// <summary>Recomputes the "has a wire" flag of every connector. Simple and cheap for tens of nodes.</summary>
    private void UpdateConnectedFlags()
    {
        foreach (ConnectorViewModel connector in AllConnectors())
        {
            connector.IsConnected = Connections.Any(c => c.Source == connector || c.Target == connector);
        }
    }

    private void OnSelectedNodesChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        SelectedNode = SelectedNodes.LastOrDefault(); // the most recently selected node is "the" selected one

    partial void OnSelectedNodeChanged(NodeViewModel? value) => RequestRefresh(); // other full-res preview

    partial void OnPreviewChanged(Bitmap? oldValue, Bitmap? newValue) => oldValue?.Dispose();

    /// <summary>
    /// What a node's thumbnail / the preview shows: its own first image output, or - for the Output
    /// node - the output wired into it, looked up in the graph.
    /// </summary>
    private OutputRef? PreviewSourceOf(NodeViewModel node)
    {
        if (!node.IsOutput)
        {
            return node.PreviewOutput;
        }
        Connection? feeding = _graph.GetInputConnection(node.Node.Id, OutputNode.InputPort);
        return feeding is null ? null : new OutputRef(feeding.SourceNodeId, feeding.SourcePortId);
    }

    // ---- evaluation ----

    /// <summary>Schedules ONE evaluation after the current UI work, however many times it is called.</summary>
    private void RequestRefresh()
    {
        if (_refreshQueued)
        {
            return;
        }
        _refreshQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _refreshQueued = false;
            _ = RefreshAsync();
        }, DispatcherPriority.Background);
    }

    private async Task RefreshAsync()
    {
        StatusText = "Processing...";
        try
        {
            // Nothing selected -> show the pipeline result (the Output node's input).
            OutputRef? fullResolution = PreviewSourceOf(SelectedNode ?? _outputNode);
            using EvaluationReport? report = await _session.EvaluateAsync(_graph, fullResolution);
            if (report is null)
            {
                return; // replaced by a newer request
            }

            foreach (NodeViewModel node in Nodes)
            {
                node.Apply(report, PreviewSourceOf(node));
            }
            Preview = report.FullResolution is { } full ? MatBitmapConverter.ToBitmap(full) : null;
            StatusText = $"Done: {report.Stats.Computed} computed, {report.Stats.Reused} reused."
                         + (SelectedNode is null ? " Preview: Output." : $" Preview: {SelectedNode.Title}.");
        }
        catch (Exception ex)
        {
            StatusText = $"Error: {ex.Message}";
        }
    }
}
