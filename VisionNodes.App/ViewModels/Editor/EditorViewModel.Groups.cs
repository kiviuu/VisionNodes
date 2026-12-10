using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Input;
using Avalonia;
using CommunityToolkit.Mvvm.Input;
using VisionNodes.App.ViewModels.Parameters;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Groups;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.Scripting;
using VisionNodes.Core.Nodes.Utility;
using VisionNodes.Core.Serialization;

namespace VisionNodes.App.ViewModels.Editor;

/// <summary>One part of the path above the canvas ("Graph > Segment > Clean"); a click goes to that level.</summary>
public sealed class BreadcrumbViewModel(string name, int depth, bool isCurrent, ICommand command)
{
    public string Name { get; } = name;

    /// <summary>0 = the main graph, 1 = the first group opened, ...</summary>
    public int Depth { get; } = depth;

    /// <summary>The level shown now (drawn bold, not clickable).</summary>
    public bool IsCurrent { get; } = isCurrent;

    /// <summary>No "&gt;" before the first part.</summary>
    public bool HasSeparator => Depth > 0;

    public ICommand Command { get; } = command;
}

/// <summary>A parameter together with the group it is shown on / removed from (parameter menus).</summary>
public sealed record ParameterOnGroup(GroupNode Group, ParameterViewModel Parameter);

// Groups: collapsing nodes into one (Ctrl+G), expanding them back, opening a group to edit its content, and
// inner parameters shown on the group.
public partial class EditorViewModel
{
    // The main graph: what is evaluated, saved and recorded by undo - whatever level the canvas shows.
    private Graph _rootGraph = new();

    // The groups opened, from the outermost; empty = the canvas shows the main graph.
    private List<GroupNode> _path = new();

    // Canvas layout of EVERY level. The canvas shows only one level at a time; the others keep their positions
    // and frames here. Node ids are unique in the whole project, so one dictionary holds all positions.
    private Dictionary<Guid, NodePosition> _positions = new();
    private Dictionary<Guid, List<FrameDocument>> _frames = new(); // by group id, RootLevel = the main graph

    // Where the user looked at each level: going back out returns to the same spot.
    private readonly Dictionary<Guid, (Point Location, double Zoom)> _viewports = new();

    private static readonly Guid RootLevel = Guid.Empty;

    // Distance between a new group's content and its two connection points.
    private const double ConnectionPointGap = 120;

    /// <summary>The path above the canvas while a group is open ("Graph > Segment").</summary>
    public ObservableCollection<BreadcrumbViewModel> Breadcrumbs { get; } = new();

    /// <summary>A group is open: the path is shown and Backspace goes back out.</summary>
    public bool IsInsideGroup => _path.Count > 0;

    private GroupNode? CurrentGroup => _path.Count == 0 ? null : _path[^1];

    private Guid LevelKey => CurrentGroup?.Id ?? RootLevel;

    // ---- levels ----

    /// <summary>
    /// Shows one level on the canvas: the main graph (empty path) or the content of the last group in
    /// <paramref name="path"/>. Builds new ViewModels for it - simple and impossible to get out of sync; the
    /// thumbnails come back with the refresh that follows.
    /// </summary>
    /// <param name="storeCurrent">Remember the positions of the level shown so far (false when it is gone anyway).</param>
    /// <param name="keepDisplay">Undo / redo: see ReplaceGraph - a node of the new level shows what its old ViewModel did.</param>
    private void ShowLevel(IReadOnlyList<GroupNode> path, IReadOnlySet<Guid>? selectIds, bool storeCurrent, bool keepDisplay = false)
    {
        bool levelChanges = !path.Select(g => g.Id).SequenceEqual(_path.Select(g => g.Id));
        if (storeCurrent)
        {
            StoreLevelLayout();
        }
        if (levelChanges)
        {
            _viewports[LevelKey] = (ViewportLocation, ViewportZoom);
        }

        // Disposed only after the new ViewModels are built: with keepDisplay they first hand their thumbnails over.
        List<NodeViewModel> previous = Nodes.Where(n => n != _outputNode).ToList();
        SelectedItems.Clear();
        Connections.Clear();
        CanvasItems.Clear();

        _path = path.ToList();
        _graph = CurrentGroup?.Inner ?? _rootGraph;

        // Frames first: they are drawn under the nodes.
        foreach (FrameDocument frame in FramesOf(LevelKey))
        {
            CanvasItems.Add(FrameViewModel.FromDocument(frame, FrameResizedCommand));
        }
        foreach (Node node in _graph.Nodes)
        {
            NodePosition p = _positions.GetValueOrDefault(node.Id);
            var location = new Point(p.X, p.Y);
            if (node == _outputNode.Node)
            {
                _outputNode.Location = location; // the same ViewModel on every visit (see _outputNode)
                CanvasItems.Add(_outputNode);
            }
            else
            {
                CanvasItems.Add(CreateNodeViewModel(node, location));
            }
        }
        Dictionary<Guid, NodeViewModel> shown = Nodes.ToDictionary(n => n.Node.Id);
        foreach (NodeViewModel old in previous)
        {
            if (keepDisplay && shown.TryGetValue(old.Node.Id, out NodeViewModel? replacement) && replacement != _outputNode)
            {
                replacement.TakeDisplayFrom(old);
            }
            old.Dispose(); // thumbnails hold native memory (a handed-over one is not the old ViewModel's any more)
        }

        // Wires: find the two connector ViewModels for each Core connection.
        foreach (Connection connection in _graph.Connections)
        {
            ConnectorViewModel source = shown[connection.SourceNodeId].Outputs.First(c => c.Port.Id == connection.SourcePortId);
            ConnectorViewModel target = shown[connection.TargetNodeId].Inputs.First(c => c.Port.Id == connection.TargetPortId);
            Connections.Add(new ConnectionViewModel(source, target, connection));
        }
        RefreshConnectors();

        foreach (CanvasItemViewModel item in CanvasItems.Where(item => selectIds?.Contains(IdOf(item)) == true))
        {
            SelectedItems.Add(item);
        }

        if (levelChanges)
        {
            // Back where the user was - or, on a first visit, the content's top-left corner in view.
            if (_viewports.TryGetValue(LevelKey, out (Point Location, double Zoom) view))
            {
                ViewportZoom = view.Zoom;
                ViewportLocation = view.Location;
            }
            else if (Nodes.Any())
            {
                ViewportLocation = new Point(Nodes.Min(n => n.Location.X) - 80, Nodes.Min(n => n.Location.Y) - 80);
            }
        }
        UpdateBreadcrumbs();
        RequestRefresh();
    }

    /// <summary>Writes the positions and frames of the level shown into the layout store.</summary>
    private void StoreLevelLayout()
    {
        foreach (NodeViewModel node in Nodes)
        {
            _positions[node.Node.Id] = new NodePosition(node.Location.X, node.Location.Y);
        }
        _frames[LevelKey] = Frames.Select(f => f.ToDocument()).ToList();
    }

    private IReadOnlyList<FrameDocument> FramesOf(Guid level) =>
        _frames.TryGetValue(level, out List<FrameDocument>? frames) ? frames : [];

    private Dictionary<Guid, IReadOnlyList<FrameDocument>> GroupFramesForSaving() =>
        _frames.Where(pair => pair.Key != RootLevel).ToDictionary(pair => pair.Key, pair => (IReadOnlyList<FrameDocument>)pair.Value);

    /// <summary>Pasted / inserted nodes may be groups: their content's positions and frames join the store.</summary>
    private void AdoptLayout(GraphLoadResult loaded)
    {
        foreach ((Guid id, NodePosition position) in loaded.Positions)
        {
            _positions[id] = position;
        }
        foreach ((Guid id, IReadOnlyList<FrameDocument> frames) in loaded.GroupFrames)
        {
            _frames[id] = frames.ToList();
        }
    }

    /// <summary>The groups with these ids, each inside the previous one; stops at the first that does not exist.</summary>
    private List<GroupNode> ResolvePath(IReadOnlyList<Guid>? ids)
    {
        var path = new List<GroupNode>();
        Graph graph = _rootGraph;
        foreach (Guid id in ids ?? [])
        {
            if (graph.FindNode(id) is not GroupNode group)
            {
                break;
            }
            path.Add(group);
            graph = group.Inner;
        }
        return path;
    }

    private void UpdateBreadcrumbs()
    {
        Breadcrumbs.Clear();
        Breadcrumbs.Add(new BreadcrumbViewModel("Graph", 0, _path.Count == 0, GoToLevelCommand));
        for (int i = 0; i < _path.Count; i++)
        {
            Breadcrumbs.Add(new BreadcrumbViewModel(_path[i].Name, i + 1, i == _path.Count - 1, GoToLevelCommand));
        }
        OnPropertyChanged(nameof(IsInsideGroup));
        GoUpCommand.NotifyCanExecuteChanged();
    }

    /// <summary>The graph (main or a group's content, at any depth) that contains the node; null if none does.</summary>
    private Graph? GraphContaining(Guid nodeId)
    {
        return Search(_rootGraph);

        Graph? Search(Graph graph) =>
            graph.FindNode(nodeId) is not null
                ? graph
                : graph.Nodes.OfType<GroupNode>().Select(g => Search(g.Inner)).FirstOrDefault(found => found is not null);
    }

    /// <summary>
    /// The type that really flows out of an output, taken from the expanded main graph - inside a group the
    /// group's own graph only knows the widest type its inputs accept. Falls back to the level's own answer
    /// for outputs the expanded graph does not contain (inside a bypassed group, an unconnected group input).
    /// </summary>
    private PortType ActualType(OutputRef output, GraphSnapshot? snapshot = null)
    {
        snapshot ??= _rootGraph.CreateSnapshot();
        OutputRef real = snapshot.ResolveAlias(output);
        if (snapshot.Nodes.Any(n => n.Id == real.NodeId))
        {
            return snapshot.GetOutputType(real.NodeId, real.PortId);
        }
        Graph graph = GraphContaining(output.NodeId) ?? _graph;
        return graph.GetOutputType(output.NodeId, output.PortId);
    }

    // ---- navigation ----

    /// <summary>Double-click on a group (or its menu): show its content.</summary>
    [RelayCommand(CanExecute = nameof(CanOpenGroup))]
    private void OpenGroup(NodeViewModel? node)
    {
        node ??= SelectedNode;
        // Nodes.Contains: a ViewModel from a level that is no longer shown (a click that arrived late) does nothing.
        if (node?.Node is not GroupNode group || !Nodes.Contains(node))
        {
            return;
        }
        ShowLevel([.. _path, group], selectIds: null, storeCurrent: true);
        StatusText = $"Inside the group '{group.Name}'. Backspace, or the path above the canvas, goes back out.";
    }

    private bool CanOpenGroup(NodeViewModel? node) => (node ?? SelectedNode)?.IsGroup == true;

    /// <summary>A click on the path above the canvas: that level (0 = the main graph).</summary>
    [RelayCommand]
    private void GoToLevel(int depth)
    {
        if (depth < 0 || depth >= _path.Count)
        {
            return; // the level shown, or nonsense
        }
        // The group we come out of is selected: the user sees at once where they were.
        ShowLevel(_path.Take(depth).ToList(), selectIds: new HashSet<Guid> { _path[depth].Id }, storeCurrent: true);
        StatusText = depth == 0 ? "Back in the main graph." : $"Back in the group '{_path[^1].Name}'.";
    }

    /// <summary>Backspace on the canvas: one level up.</summary>
    [RelayCommand(CanExecute = nameof(IsInsideGroup))]
    private void GoUp() => GoToLevel(_path.Count - 1);

    // ---- group / ungroup ----

    /// <summary>Ctrl+G: the selected nodes become one group in their place. One undo step.</summary>
    [RelayCommand(CanExecute = nameof(CanGroupSelection))]
    private void GroupSelection()
    {
        List<NodeViewModel> nodes = SelectedNodes.Where(n => !n.IsProtected).ToList();
        if (nodes.Count == 0)
        {
            return;
        }
        string before = CaptureSnapshot();
        GroupNode? created = null;
        Edit("Group", () =>
        {
            // Measured BEFORE the nodes leave the canvas: the group goes to their top-left corner, the connection
            // points to the left and right of them (in the group's own canvas, the nodes keep their positions).
            Dictionary<NodeViewModel, Size> sizes = SizesForLayout(nodes);
            Rect content = nodes.Select(n => new Rect(n.Location, sizes[n])).Aggregate((a, b) => a.Union(b));
            StoreLevelLayout();
            try
            {
                created = Grouping.Group(_graph, nodes.Select(n => n.Node.Id).ToList());
            }
            catch (InvalidOperationException ex)
            {
                // Should never happen (the same wires are restored). If it does, the graph may be half-changed:
                // put the state from before back, so the user loses nothing.
                RestoreSnapshot(before);
                StatusText = $"Cannot group: {ex.Message}";
                return;
            }
            double middle = content.Center.Y - EstimatedNodeHeight / 2;
            _positions[created.Id] = new NodePosition(content.X, content.Y);
            _positions[created.InputNode.Id] = new NodePosition(content.X - ConnectionPointGap - EstimatedNodeWidth, middle);
            _positions[created.OutputNode.Id] = new NodePosition(content.Right + ConnectionPointGap, middle);
            ShowLevel(_path, selectIds: new HashSet<Guid> { created.Id }, storeCurrent: false);
        });
        if (created is not null)
        {
            StatusText = $"Grouped {nodes.Count} node{(nodes.Count == 1 ? "" : "s")} ({created.Inputs.Count} in, " +
                         $"{created.Outputs.Count} out). Double-click the group to edit it; Ctrl+Shift+G ungroups it.";
        }
    }

    private bool CanGroupSelection() => SelectedNodes.Any(n => !n.IsProtected);

    /// <summary>Ctrl+Shift+G: the selected groups are replaced by their content, wired as before. One undo step.</summary>
    [RelayCommand(CanExecute = nameof(CanUngroupSelection))]
    private void UngroupSelection()
    {
        List<NodeViewModel> groups = SelectedNodes.Where(n => n.IsGroup).ToList();
        var moved = new HashSet<Guid>();
        var problems = new List<string>();
        Edit("Ungroup", () =>
        {
            StoreLevelLayout();
            foreach (NodeViewModel groupView in groups)
            {
                var group = (GroupNode)groupView.Node;
                IReadOnlyList<FrameDocument> innerFrames = FramesOf(group.Id);
                if (!Grouping.TryUngroup(_graph, group.Id, out IReadOnlyList<Node> content, out string? problem))
                {
                    problems.Add(problem ?? $"Cannot ungroup '{group.Name}'.");
                    continue;
                }
                // The content keeps its shape; its top-left corner lands where the group was.
                List<NodePosition> corners = content.Select(n => _positions.GetValueOrDefault(n.Id))
                    .Concat(innerFrames.Select(f => new NodePosition(f.X, f.Y))).ToList();
                double dx = groupView.Location.X - (corners.Count == 0 ? 0 : corners.Min(c => c.X));
                double dy = groupView.Location.Y - (corners.Count == 0 ? 0 : corners.Min(c => c.Y));
                foreach (Node node in content)
                {
                    NodePosition p = _positions.GetValueOrDefault(node.Id);
                    _positions[node.Id] = new NodePosition(p.X + dx, p.Y + dy);
                    moved.Add(node.Id);
                }
                _frames[LevelKey] = FramesOf(LevelKey).Concat(innerFrames.Select(f => new FrameDocument
                {
                    Id = f.Id, Title = f.Title, Text = f.Text, Color = f.Color,
                    X = f.X + dx, Y = f.Y + dy, Width = f.Width, Height = f.Height
                })).ToList();
                _frames.Remove(group.Id);
            }
            ShowLevel(_path, selectIds: moved, storeCurrent: false);
        });
        StatusText = problems.Count > 0
            ? string.Join(" ", problems)
            : $"Ungrouped: {moved.Count} node{(moved.Count == 1 ? "" : "s")} back in place (selected).";
    }

    private bool CanUngroupSelection() => SelectedNodes.Any(n => n.IsGroup);

    // ---- the group's ports, changed from inside ----

    /// <summary>
    /// A "+" accepts a wire from any node of the open group - not from the other connection point (a port
    /// leading straight from the group's input to its output would be a port that does nothing).
    /// </summary>
    private static bool CanConnectThroughNewPort(ConnectorViewModel output, ConnectorViewModel input)
    {
        ConnectorViewModel other = output.IsAddPort ? input : output; // the end that is not the "+"
        return !other.IsAddPort && !other.Node.IsConnectionPoint;
    }

    /// <summary>
    /// A wire dropped on a "+": the group gets a new port named after the other end, with the type of the data
    /// it carries (a new output) or accepts (a new input), and the wire goes to that port. Part of the "Connect"
    /// undo step. If the wire is then refused (it would break a wire outside), the port is removed again.
    /// </summary>
    private void ConnectThroughNewPort(ConnectorViewModel output, ConnectorViewModel input)
    {
        if (CurrentGroup is not { } group || !CanConnectThroughNewPort(output, input))
        {
            StatusText = "Connect a node of the group to the \"+\" of its input or output.";
            return;
        }
        StoreLevelLayout();
        GroupPort port;
        ConnectResult result;
        if (input.IsAddPort)
        {
            // A new OUTPUT of the group, fed by this node's output - with the type that really flows there.
            PortType type = ActualType(new OutputRef(output.Node.Node.Id, output.Port.Id));
            port = group.AddGroupOutput(output.Port.DisplayName, type);
            result = _graph.Connect(output.Node.Node.Id, output.Port.Id, group.OutputNode.Id, port.Id);
        }
        else
        {
            // A new INPUT of the group, feeding this node's input - with the widest type that input accepts.
            port = group.AddGroupInput(input.Port.DisplayName, input.Port.Type);
            result = _graph.Connect(group.InputNode.Id, port.Id, input.Node.Node.Id, input.Port.Id, replaceExisting: true);
        }
        if (!result.IsSuccess)
        {
            group.RemoveGroupPort(port.Id);
            StatusText = result.Message ?? "Connection rejected.";
            return;
        }
        // The connection point got a new connector: its ViewModel (a fixed list of connectors) is rebuilt with the level.
        ShowLevel(_path, selectIds: SelectedItems.Select(IdOf).ToHashSet(), storeCurrent: false);
        StatusText = $"The group '{group.Name}' has a new {(input.IsAddPort ? "output" : "input")} '{port.Name}'.";
    }

    /// <summary>
    /// Connection point menu: removes the group's ports that have no wire INSIDE (they carry nothing). Wires
    /// outside on those ports go too. One undo step.
    /// </summary>
    [RelayCommand]
    private void RemoveUnusedGroupPorts()
    {
        if (CurrentGroup is not { } group)
        {
            return;
        }
        IReadOnlyList<string> unused = group.PortsUnusedInside();
        if (unused.Count == 0)
        {
            StatusText = "Every port of the group is connected inside.";
            return;
        }
        Edit("Remove unused group ports", () =>
        {
            StoreLevelLayout();
            foreach (string portId in unused)
            {
                group.RemoveGroupPort(portId);
            }
            ShowLevel(_path, selectIds: SelectedItems.Select(IdOf).ToHashSet(), storeCurrent: false);
        });
        StatusText = $"Removed {unused.Count} unused port{(unused.Count == 1 ? "" : "s")} of the group '{group.Name}'.";
    }

    // ---- reroute points ----

    /// <summary>
    /// Double-click on a wire: a reroute point there. It carries the wire's kind of data, so both new wires are
    /// valid; one undo step.
    /// </summary>
    public void InsertReroute(ConnectionViewModel wire, Point location)
    {
        if (!Connections.Contains(wire))
        {
            return; // replaced meanwhile
        }
        Edit("Add reroute point", () =>
        {
            PortType type = ActualType(new OutputRef(wire.Source.Node.Node.Id, wire.Source.Port.Id));
            var reroute = new RerouteNode { Carries = RerouteNode.KindOf(type) };
            _graph.Disconnect(wire.Model);
            Connections.Remove(wire);
            // The view draws the point as a ring (RerouteViewModel.Size): its centre goes where the user clicked.
            NodeViewModel point = AddNode(reroute, location - new Vector(RerouteViewModel.Size / 2, RerouteViewModel.Size / 2));
            ConnectCore(wire.Source, point.Inputs[0]);
            ConnectCore(point.Outputs[0], wire.Target);
        });
        StatusText = "Reroute point added: drag its ring to move it; Delete removes it and keeps the wire.";
    }

    /// <summary>
    /// For reroute points about to be deleted: the wires that must survive them - from the first real output before
    /// the (chain of) deleted points to every input after them that stays.
    /// </summary>
    private List<(ConnectorViewModel Source, ConnectorViewModel Target)> WiresThroughDeletedReroutes(IReadOnlyList<NodeViewModel> nodes)
    {
        var deleting = nodes.ToHashSet();
        var wires = new List<(ConnectorViewModel, ConnectorViewModel)>();
        foreach (RerouteViewModel point in deleting.OfType<RerouteViewModel>())
        {
            // Upstream through deleted points to a real output that stays; none -> nothing to keep.
            ConnectorViewModel? source = point.Input;
            while (source is not null && source.Node is RerouteViewModel upstream && deleting.Contains(upstream))
            {
                source = Connections.FirstOrDefault(c => c.Target == upstream.Input)?.Source;
            }
            if (source is null || deleting.Contains(source.Node))
            {
                continue;
            }
            foreach (ConnectionViewModel leaving in Connections.Where(c => c.Source == point.Output && !deleting.Contains(c.Target.Node)))
            {
                wires.Add((source, leaving.Target));
            }
        }
        return wires;
    }

    // ---- names ----

    /// <summary>
    /// The port the node menu was opened on, when it can be renamed (a group's port, outside on the group or
    /// inside on its connection point); null otherwise. Set by the view, which knows what was clicked.
    /// </summary>
    public ConnectorViewModel? ContextPort
    {
        get => _contextPort;
        set
        {
            _contextPort = value is not null && CanRenamePort(value) ? value : null;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasContextPort));
            OnPropertyChanged(nameof(ContextPortHeader));
        }
    }
    private ConnectorViewModel? _contextPort;

    public bool HasContextPort => _contextPort is not null;

    public string ContextPortHeader => _contextPort is null ? "" : $"Rename port '{_contextPort.Title}'...";

    /// <summary>A port of a group - not the "+", which is no port yet.</summary>
    public static bool CanRenamePort(ConnectorViewModel connector) =>
        !connector.IsAddPort && (connector.Node.IsGroup || connector.Node.IsConnectionPoint);

    /// <summary>Rename dialog (F2, node menu): a group's or a Python node's name - its Name parameter. One undo step.</summary>
    public void RenameNode(NodeViewModel node, string name)
    {
        if (node.Node is PythonNode python)
        {
            if (name.Trim() == python.Title)
            {
                return;
            }
            Edit("Rename node", () =>
            {
                python.Title = name;
                node.ReloadParameters();
                node.NotifyTitleChanged();
            });
            StatusText = python.Title.Length > 0 ? $"The node is now called '{python.Title}'." : "The node is called Python again.";
            return;
        }
        if (node.Node is not GroupNode group || name == group.Name)
        {
            return;
        }
        Edit("Rename group", () =>
        {
            group.Name = name;
            node.ReloadParameters();   // the Name field in the panel
            node.NotifyTitleChanged(); // the header
        });
        StatusText = $"The group is now called '{group.Name}'.";
    }

    /// <summary>
    /// Rename dialog (double-click on a port name, node menu): a port of a group - seen from outside (on the
    /// group) or from inside (on its input / output point). The id stays, so no wire changes. One undo step.
    /// </summary>
    public void RenameGroupPort(ConnectorViewModel connector, string name)
    {
        // Outside the port belongs to the group node itself; inside, a connection point's port is the open group's.
        GroupNode? group = connector.Node.Node as GroupNode ?? (connector.Node.IsConnectionPoint ? CurrentGroup : null);
        if (group is null || !CanRenamePort(connector) || name == connector.Title)
        {
            return;
        }
        string? given = null;
        Edit("Rename port", () =>
        {
            StoreLevelLayout();
            given = group.RenameGroupPort(connector.Port.Id, name);
            // Port names are fixed in the connector ViewModels: the level is rebuilt with the new ones.
            ShowLevel(_path, selectIds: SelectedItems.Select(IdOf).ToHashSet(), storeCurrent: false);
        });
        if (given is not null)
        {
            StatusText = $"Port renamed to '{given}'.";
        }
    }

    // ---- parameters shown on a group ----

    /// <summary>
    /// The group's panel: its own parameters, then the inner parameters shown on it ("Gaussian blur: Sigma").
    /// They edit the inner node directly - the same objects, so both panels always agree.
    /// </summary>
    private IEnumerable<ParameterViewModel> ExposedParameters(GroupNode group)
    {
        foreach (ExposedParameter exposed in group.Exposed)
        {
            if (group.FindInside(exposed.NodeId) is not { } owner
                || _registry.GetDescriptor(owner).FindParameter(exposed.Parameter) is not { } descriptor)
            {
                continue; // the inner node was deleted meanwhile
            }
            ParameterViewModel parameter = ParameterViewModel.Create(owner, descriptor, _dialogs, OnParameterChanged);
            parameter.DisplayName = $"{TitleOf(owner)}: {descriptor.DisplayName}";
            parameter.ExposedOn = group;
            parameter.MenuFactory = BuildParameterMenu;
            yield return parameter;
        }
    }

    private string TitleOf(Node node) => node is GroupNode group ? group.Name : _registry.GetDescriptor(node).DisplayName;

    /// <summary>The right-click menu of a parameter in the panel (built when it opens).</summary>
    private IReadOnlyList<MenuItemViewModel> BuildParameterMenu(ParameterViewModel parameter)
    {
        var items = new List<MenuItemViewModel>();
        // In a group's panel: hide it there again.
        if (parameter.ExposedOn is { } owner)
        {
            items.Add(new MenuItemViewModel($"Remove from the group '{owner.Name}'", command: RemoveParameterFromGroupCommand,
                commandParameter: new ParameterOnGroup(owner, parameter)));
        }
        // Inside a group: show it on the group that is open (or hide it there again).
        if (CurrentGroup is { } current && current != parameter.ExposedOn && current.FindInside(parameter.TargetNode.Id) is not null)
        {
            bool shown = current.Exposed.Contains(new ExposedParameter(parameter.TargetNode.Id, parameter.ParameterName));
            items.Add(shown
                ? new MenuItemViewModel($"Remove from the group '{current.Name}'", command: RemoveParameterFromGroupCommand,
                    commandParameter: new ParameterOnGroup(current, parameter))
                : new MenuItemViewModel($"Show on the group '{current.Name}'", command: ShowParameterOnGroupCommand,
                    commandParameter: new ParameterOnGroup(current, parameter),
                    toolTip: "The parameter appears in the group's panel too; changing it there changes this node"));
        }
        return items;
    }

    [RelayCommand]
    private void ShowParameterOnGroup(ParameterOnGroup target)
    {
        Edit("Show parameter on group", () => target.Group.Expose(target.Parameter.TargetNode.Id, target.Parameter.ParameterName));
        StatusText = $"'{target.Parameter.DisplayName}' is now shown on the group '{target.Group.Name}'.";
    }

    [RelayCommand]
    private void RemoveParameterFromGroup(ParameterOnGroup target)
    {
        Edit("Remove parameter from group", () =>
        {
            target.Group.Unexpose(target.Parameter.TargetNode.Id, target.Parameter.ParameterName);
            // The group's panel, when the group is on this level, follows at once.
            if (Nodes.FirstOrDefault(n => n.Node == target.Group) is { } groupView)
            {
                groupView.AppendParameters(ExposedParameters(target.Group));
            }
        });
        StatusText = $"'{target.Parameter.DisplayName}' is no longer shown on the group '{target.Group.Name}'.";
    }
}
