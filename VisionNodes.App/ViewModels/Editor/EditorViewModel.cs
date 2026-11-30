using System;
using System.Collections.ObjectModel;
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
/// That way the canvas can never show something the graph would not allow.
/// </para>
/// <para>
/// No Nodify types here: the view (EditorView.axaml) is the only place that knows the canvas library.
/// </para>
/// </remarks>
public partial class EditorViewModel : ViewModelBase
{
    private readonly NodeRegistry _registry;
    private readonly IFileDialogService _dialogs;
    private readonly Graph _graph = new();
    private readonly EvaluationSession _session = new(thumbnailSize: 160);
    private bool _refreshQueued;

    public EditorViewModel(NodeRegistry registry, IFileDialogService dialogs)
    {
        _registry = registry;
        _dialogs = dialogs;
        PendingConnection = new PendingConnectionViewModel(this);

        // Every pipeline starts with an image: put a Load node on the canvas right away.
        AddNode(new LoadImageNode(), new Point(60, 80));
    }

    /// <summary>Nodes on the canvas (Nodify's ItemsSource).</summary>
    public ObservableCollection<NodeViewModel> Nodes { get; } = new();

    /// <summary>Wires on the canvas (Nodify's Connections).</summary>
    public ObservableCollection<ConnectionViewModel> Connections { get; } = new();

    public PendingConnectionViewModel PendingConnection { get; }

    /// <summary>Top-left corner of the visible part of the canvas (two-way with the editor's panning).</summary>
    [ObservableProperty]
    public partial Point ViewportLocation { get; set; }

    [ObservableProperty]
    public partial double ViewportZoom { get; set; } = 1;

    /// <summary>The node whose parameters and full-resolution preview are shown.</summary>
    [ObservableProperty]
    public partial NodeViewModel? SelectedNode { get; set; }

    [ObservableProperty]
    public partial Bitmap? Preview { get; set; }

    [ObservableProperty]
    public partial string StatusText { get; set; } = "Open an image to start.";

    // ---- editing ----

    /// <summary>Adds a new node of the given type in the visible part of the canvas and selects it.</summary>
    public NodeViewModel AddNode(NodeDescriptor descriptor)
    {
        // Cascade new nodes a little, so several added in a row do not hide each other.
        double offset = 40 + 30 * (Nodes.Count % 8);
        return AddNode(descriptor.Create(), ViewportLocation + new Point(offset + 200, offset));
    }

    /// <summary>"Open image": reuse the selected Load node, or create a new one.</summary>
    public void OpenImage(string path)
    {
        NodeViewModel loadNode = SelectedNode?.Node is LoadImageNode
            ? SelectedNode
            : Nodes.FirstOrDefault(n => n.Node is LoadImageNode { FilePath: null })
              ?? AddNode(new LoadImageNode(), ViewportLocation + new Point(60, 80));

        ((LoadImageNode)loadNode.Node).FilePath = path;
        loadNode.ReloadParameters(); // the path was set behind the panel's back
        Select(loadNode);
        RequestRefresh();
    }

    /// <summary>Called when a wire is dropped on a connector (see PendingConnectionViewModel).</summary>
    public void Connect(ConnectorViewModel first, ConnectorViewModel second)
    {
        // The user may drag in either direction: from an output to an input or the other way round.
        if (first.IsInput == second.IsInput)
        {
            StatusText = "Connect an output to an input.";
            return;
        }
        ConnectorViewModel output = first.IsInput ? second : first;
        ConnectorViewModel input = first.IsInput ? first : second;

        // Core decides. replaceExisting: dropping on an occupied input replaces its old wire,
        // the usual behaviour of node editors.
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

    [RelayCommand]
    private void DeleteSelection()
    {
        foreach (NodeViewModel node in Nodes.Where(n => n.IsSelected).ToList())
        {
            _graph.RemoveNode(node.Node.Id); // Core removes the node's connections too...
            RemoveConnectionViewModels(c => c.Source.Node == node || c.Target.Node == node); // ...and so do we
            Nodes.Remove(node);
            node.Dispose();
        }
        SelectedNode = Nodes.FirstOrDefault(n => n.IsSelected);
        UpdateConnectedFlags();
        RequestRefresh();
    }

    private NodeViewModel AddNode(Node node, Point location)
    {
        _graph.AddNode(node);
        var viewModel = new NodeViewModel(node, _registry.GetDescriptor(node), location, _dialogs,
            RequestRefresh, OnNodeSelectionChanged);
        Nodes.Add(viewModel);
        Select(viewModel);
        RequestRefresh();
        return viewModel;
    }

    private void Select(NodeViewModel node)
    {
        foreach (NodeViewModel other in Nodes)
        {
            other.IsSelected = other == node;
        }
    }

    private void OnNodeSelectionChanged(NodeViewModel node)
    {
        if (node.IsSelected)
        {
            SelectedNode = node;
        }
        else if (SelectedNode == node)
        {
            // The shown node was deselected: show another selected one, if any.
            SelectedNode = Nodes.LastOrDefault(n => n.IsSelected);
        }
    }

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
        foreach (NodeViewModel node in Nodes)
        {
            foreach (ConnectorViewModel connector in node.Inputs.Concat(node.Outputs))
            {
                connector.IsConnected = Connections.Any(c => c.Source == connector || c.Target == connector);
            }
        }
    }

    partial void OnSelectedNodeChanged(NodeViewModel? value) => RequestRefresh(); // other full-res preview

    partial void OnPreviewChanged(Bitmap? oldValue, Bitmap? newValue) => oldValue?.Dispose();

    // ---- evaluation (same mechanism as the pipeline list before) ----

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
            using EvaluationReport? report = await _session.EvaluateAsync(_graph, SelectedNode?.PreviewOutput);
            if (report is null)
            {
                return; // replaced by a newer request
            }

            foreach (NodeViewModel node in Nodes)
            {
                node.Apply(report);
            }
            Preview = report.FullResolution is { } full ? MatBitmapConverter.ToBitmap(full) : null;
            StatusText = $"Done: {report.Stats.Computed} computed, {report.Stats.Reused} reused.";
        }
        catch (Exception ex)
        {
            StatusText = $"Error: {ex.Message}";
        }
    }
}
