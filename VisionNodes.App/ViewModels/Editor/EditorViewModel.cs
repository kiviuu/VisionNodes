using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VisionNodes.App.Controls;
using VisionNodes.App.Imaging;
using VisionNodes.App.Services;
using VisionNodes.App.ViewModels.Parameters;
using VisionNodes.Core.Algorithms;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Groups;
using VisionNodes.Core.IO;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.IO;
using VisionNodes.Core.Nodes.Utility;
using VisionNodes.Core.Registry;
using VisionNodes.Core.Serialization;
using VisionNodes.Core.Templates;
// Alias instead of "using OpenCvSharp": OpenCvSharp also has Point, Size, Rect... which would clash
// with Avalonia's types of the same names used in this file.
using Mat = OpenCvSharp.Mat;

namespace VisionNodes.App.ViewModels.Editor;

/// <summary>
/// The node editor: keeps the Core <see cref="Graph"/> and the canvas ViewModels in sync,
/// re-evaluates the graph after every change and records undo history.
/// </summary>
/// <remarks>
/// <para>
/// Rule 1: every edit goes to the Core graph FIRST, and the ViewModels follow only if Core accepted it.
/// Rule 2: every user edit runs inside <see cref="Edit"/>, which records it in the undo history.
/// Rule 3: replacing the whole graph (New, Open, Undo, Redo) always goes through <see cref="ReplaceGraph"/>.
/// </para>
/// <para>No Nodify types here: the view (EditorView.axaml) is the only place that knows the canvas library.</para>
/// </remarks>
public partial class EditorViewModel : ViewModelBase
{
    private static readonly Point DefaultLoadPosition = new(60, 120);
    private static readonly Point DefaultOutputPosition = new(480, 120);

    private readonly NodeRegistry _registry;
    private readonly IFileDialogService _dialogs;
    // The SYSTEM clipboard (images for other programs). Not to be confused with _clipboard in the
    // .Clipboard.cs part: the in-app buffer for copied nodes.
    private readonly IClipboardService _systemClipboard;
    private readonly EvaluationSession _session = new(thumbnailSize: 160);
    private readonly EditorHistory _history;

    // The graph SHOWN on the canvas: the main graph (_rootGraph, see EditorViewModel.Groups.cs), or the content
    // of the group the user opened. Edits go here; evaluations, saving and undo always take the main graph.
    private Graph _graph = new();

    // The Output node of the main graph. Kept even while a group is open (then it is not on the canvas): with
    // nothing selected, the preview still shows the pipeline's result.
    private NodeViewModel _outputNode = null!; // set by ReplaceGraph in the constructor
    private bool _refreshQueued;
    private bool _queuedIsLiveFrame; // the queued refresh only brings a new camera frame (see QueueRefresh)

    // The full-resolution image behind Preview (owned, disposed when replaced) and the type of the port
    // it came from: the bitmap is always BGRA, the real pixel values are only here.
    private Mat? _previewImage;
    private PortType? _previewType;

    // The preview bitmap shown BEFORE the current one: no longer on screen, so the next preview of the same size is
    // written into it instead of into a new bitmap (two bitmaps take turns - see MatBitmapConverter.ToBitmap).
    private WriteableBitmap? _sparePreview;

    // Our own copy of the image last put on the system clipboard (see CopyPreviewImageAsync).
    private Bitmap? _clipboardImage;

    // The mask drawn over the preview while picking (owned, disposed when replaced): which pixel belongs to
    // which region, for "Ctrl + click removes a region". Null when no mask is shown.
    private Mat? _overlayMask;

    // Incremented by every refresh: lets a refresh notice that a newer one has started meanwhile.
    private int _refreshGeneration;

    public EditorViewModel(NodeRegistry registry, IFileDialogService dialogs, IClipboardService clipboard,
        UserTemplateStore userTemplates, ITemplateDialogService templateDialogs, ICompareWindowService compareWindows,
        IPythonExportWindowService pythonExport, IPythonCodeWindowService pythonCode, SavedPythonNodesViewModel savedPythonNodes,
        IPythonSettingsWindowService pythonSettings, IDatasetReviewWindowService datasetReview, ITrainingWindowService training)
    {
        _training = training;
        _datasetReview = datasetReview;
        _savedPythonNodes = savedPythonNodes;
        _pythonSettings = pythonSettings;
        _pythonExport = pythonExport;
        _pythonCode = pythonCode;
        _compareWindows = compareWindows;
        _session.MaxParallelism = DefaultParallelism; // independent branches at the same time (Profile tab: change)
        _registry = registry;
        _dialogs = dialogs;
        _systemClipboard = clipboard;
        _userTemplates = userTemplates;
        _templateDialogs = templateDialogs;
        _builtInTemplates = BuiltInTemplates.Create(registry);
        PendingConnection = new PendingConnectionViewModel(this);
        QuickAdd = new QuickAddViewModel(registry, () => _savedPythonNodes.PaletteItems, AddFromQuickAdd);
        SelectedItems.CollectionChanged += OnSelectedItemsChanged;
        ReloadTemplates(); // reads the user's templates and builds the menus that list them (CanvasMenu too)
        WatchPythonSetup(); // before the first nodes: Python nodes get their isolation badge when created

        ReplaceGraph(CreateDefaultGraph());

        // The history starts AFTER the default graph exists: its first snapshot is "the new document".
        _history = new EditorHistory(CaptureSnapshot, RestoreSnapshot);
        _history.Changed += OnHistoryChanged;
    }

    /// <summary>
    /// Everything on the canvas - frames first, then nodes - Nodify's ItemsSource. Frames come first so
    /// that they are created (and drawn) before the nodes; ZIndex keeps them underneath anyway.
    /// </summary>
    public ObservableCollection<CanvasItemViewModel> CanvasItems { get; } = new();

    /// <summary>The nodes among the canvas items (a filtered view, not a second list to keep in sync).</summary>
    public IEnumerable<NodeViewModel> Nodes => CanvasItems.OfType<NodeViewModel>();

    public IEnumerable<FrameViewModel> Frames => CanvasItems.OfType<FrameViewModel>();

    /// <summary>Wires on the canvas (Nodify's Connections).</summary>
    public ObservableCollection<ConnectionViewModel> Connections { get; } = new();

    /// <summary>
    /// The editor's selection, bound to Nodify's SelectedItems. Avalonia keeps a bound SelectedItems
    /// collection and the control's selection model in sync in BOTH directions. Nodes and frames.
    /// </summary>
    public ObservableCollection<CanvasItemViewModel> SelectedItems { get; } = new();

    /// <summary>The selected nodes (what copy, cut, duplicate and the parameter panel work with).</summary>
    public IEnumerable<NodeViewModel> SelectedNodes => SelectedItems.OfType<NodeViewModel>();

    public PendingConnectionViewModel PendingConnection { get; }

    /// <summary>
    /// Right-click menu on empty canvas: Add frame, Paste, Insert template, then node types grouped by category.
    /// Rebuilt when the user's templates change (SetProperty raises PropertyChanged, the menu follows).
    /// </summary>
    public IReadOnlyList<MenuItemViewModel> CanvasMenu
    {
        get => _canvasMenu;
        private set => SetProperty(ref _canvasMenu, value);
    }
    private IReadOnlyList<MenuItemViewModel> _canvasMenu = [];

    /// <summary>Canvas position where the context menu was opened (set by the view).</summary>
    public Point MenuLocation { get; set; }

    /// <summary>
    /// Canvas rectangle around the selected nodes, measured by the view when the canvas menu opens (only
    /// the view knows how big a node is drawn). "Add frame" then frames them; null = nothing selected.
    /// </summary>
    public Rect? SelectionBounds { get; set; }

    [ObservableProperty]
    public partial Point ViewportLocation { get; set; }

    [ObservableProperty]
    public partial double ViewportZoom { get; set; } = 1;

    /// <summary>The node whose parameters are shown; null = nothing selected (preview shows the Output).</summary>
    [ObservableProperty]
    public partial NodeViewModel? SelectedNode { get; set; }

    [ObservableProperty]
    public partial Bitmap? Preview { get; set; }

    /// <summary>The previewed node's table (Object features, detections), or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTableShown), nameof(CanToggleTable))]
    public partial TablePreviewViewModel? PreviewTable { get; set; }

    /// <summary>The "Table" toggle in the preview header: table instead of the image for nodes that have both.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTableShown))]
    public partial bool ShowTable { get; set; }

    /// <summary>
    /// What the preview area shows. A node with ONLY a table (Object features) shows it always; a node with an
    /// image AND a table (Hough lines: overlay + list of lines) shows the image unless "Table" is on.
    /// </summary>
    public bool IsTableShown => PreviewTable is not null && (!PreviewedNodeHasImage || ShowTable);

    public bool CanToggleTable => PreviewTable is not null && PreviewedNodeHasImage;

    // "?." because the Output node does not exist yet during the first ReplaceGraph in the constructor.
    private bool PreviewedNodeHasImage => (SelectedNode ?? _outputNode)?.PreviewOutput is not null;

    /// <summary>
    /// The "Pick" toggle above the preview (shown only for nodes with [PickOnImage]). On by default: for such
    /// a node, "input image + result over it" is the most useful view anyway.
    /// </summary>
    [ObservableProperty]
    public partial bool IsPicking { get; set; } = true;

    /// <summary>The selected node's mask result, tinted, drawn over the preview while picking (owned, disposed when replaced).</summary>
    [ObservableProperty]
    public partial Bitmap? PreviewOverlay { get; set; }

    /// <summary>The selected node has parameters that can be clicked / dragged on its input image.</summary>
    public bool CanPick => SelectedNode?.Descriptor.Pick is not null;

    /// <summary>What the preview's left mouse button does right now (bound to ImageViewer.PickMode).</summary>
    public ImagePickMode PreviewPickMode => ActivePick?.Shape switch
    {
        PickShape.Point or PickShape.Points => ImagePickMode.Point,
        PickShape.Rectangle => ImagePickMode.Rectangle,
        PickShape.Strokes => ImagePickMode.Paint,
        _ => ImagePickMode.None
    };

    /// <summary>Painting (Draw mask): the brush radius of the next stroke, from the node's parameter; 1 otherwise.</summary>
    public int PickBrushRadius => ActivePick is { Shape: PickShape.Strokes } pick && SelectedNode is { } node
        ? Math.Max(1, pick.BrushRadius(node.Node))
        : 1;

    /// <summary>
    /// The selected node's current points / box, drawn on the preview while picking; null = nothing to draw.
    /// A new list on every read: the view gets a new object, so the binding always passes the change on.
    /// </summary>
    public IReadOnlyList<PixelRect>? PickMarkers
    {
        get
        {
            if (ActivePick is not { } pick || SelectedNode is not { } node)
            {
                return null;
            }
            return pick.Read(node.Node)
                // A box of size 0 means "automatic" (GrabCut: the image minus a margin) - there is no box to draw.
                .Where(region => pick.Shape != PickShape.Rectangle || (region.Width > 0 && region.Height > 0))
                .Select(region => new PixelRect(region.X, region.Y, region.Width, region.Height))
                .ToList();
        }
    }

    /// <summary>Tooltip of the preview: what the mouse does there now.</summary>
    public string PreviewHint => PreviewPickMode switch
    {
        ImagePickMode.Point when ActivePick?.IsPointList == true =>
            "Click: select only here · Shift+click: add a region · Ctrl+click on a region: remove it · Middle or right drag: pan",
        ImagePickMode.Point => "Click: set the point · Middle or right drag: pan · Wheel: zoom",
        ImagePickMode.Rectangle => "Drag: draw the box · Middle or right drag: pan · Wheel: zoom",
        ImagePickMode.Paint => "Drag: paint · Ctrl+drag: erase · Ctrl+Z: undo a stroke · Middle or right drag: pan · Wheel: zoom (the brush keeps its size on the image)",
        _ => "Wheel or pinch: zoom · Drag or two fingers: pan · Double-click: fit"
    };

    /// <summary>The selected node's pick while the Pick toggle is on; null otherwise.</summary>
    private PickDescriptor? ActivePick => IsPicking ? SelectedNode?.Descriptor.Pick : null;

    /// <summary>Image pixel under the mouse in the preview; written by the view (ImageViewer, OneWayToSource).</summary>
    [ObservableProperty]
    public partial PixelPoint? HoveredPixel { get; set; }

    /// <summary>"x 120, y 45:  R 30  G 200  B 12" - the value of the hovered pixel.</summary>
    [ObservableProperty]
    public partial string PixelInfo { get; set; } = "";

    /// <summary>"640 × 480 · Gray image" - what the preview shows.</summary>
    [ObservableProperty]
    public partial string PreviewInfo { get; set; } = "";

    /// <summary>Last message for the user (left side of the status bar).</summary>
    [ObservableProperty]
    public partial string StatusText { get; set; } = "Open an image to start.";

    /// <summary>
    /// Result of the last evaluation (right side of the status bar). Separate from StatusText, so a
    /// re-evaluation right after "Undone: ..." or "Saved ..." does not wipe that message.
    /// </summary>
    [ObservableProperty]
    public partial string EvaluationInfo { get; set; } = "";

    /// <summary>Unsaved changes exist (shown as "*" in the window title).</summary>
    public bool IsDirty => _history.IsDirty;

    /// <summary>Menu text, e.g. "Undo Add node".</summary>
    public string UndoText => _history.UndoDescription is { } d ? $"Undo {d}" : "Undo";

    public string RedoText => _history.RedoDescription is { } d ? $"Redo {d}" : "Redo";

    // ---- documents (used by MainViewModel) ----

    /// <summary>Starts a new, empty document: Load image -> Output.</summary>
    public void NewDocument()
    {
        _viewports.Clear(); // a new document starts at its own main graph
        ReplaceGraph(CreateDefaultGraph());
        _history.Reset(markSaved: true);
    }

    /// <summary>
    /// A frozen copy of the current graph, e.g. for a batch run: later edits in the editor do not affect it.
    /// </summary>
    public GraphSnapshot CreateSnapshot() => _rootGraph.CreateSnapshot();

    /// <summary>
    /// The whole project as a document (the main graph, groups with their content included); file paths
    /// relative to <paramref name="projectDirectory"/>.
    /// </summary>
    public GraphDocument CaptureDocument(string? projectDirectory)
    {
        StoreLevelLayout(); // the canvas holds the newest positions of the level shown
        return GraphSerializer.ToDocument(_rootGraph, _registry, projectDirectory, _positions, FramesOf(RootLevel),
            GroupFramesForSaving());
    }

    /// <summary>
    /// Only the level SHOWN (the main graph or the open group's content), with absolute paths: what copy and
    /// "save as template" cut the selection out of.
    /// </summary>
    private GraphDocument CaptureLevelDocument()
    {
        StoreLevelLayout();
        return GraphSerializer.ToDocument(_graph, _registry, projectDirectory: null, _positions, FramesOf(LevelKey),
            GroupFramesForSaving());
    }

    /// <summary>Replaces the editor content with a loaded document. Returns warnings to show to the user.</summary>
    /// <param name="projectDirectory">What relative paths in the document are relative to; null when they are absolute.</param>
    /// <param name="markSaved">
    /// False for a document that is not on disk as it is now (a recovered backup): it counts as unsaved from the start,
    /// so "*" in the title and the "Save changes?" question remind the user to save it.
    /// </param>
    /// <exception cref="System.IO.InvalidDataException">The document cannot be turned into a graph.</exception>
    public IReadOnlyList<string> LoadDocument(GraphDocument document, string? projectDirectory, bool markSaved = true)
    {
        // FromDocument throws before anything is touched, so a broken file leaves the editor as it was.
        GraphLoadResult loaded = GraphSerializer.FromDocument(document, _registry, projectDirectory);
        var warnings = loaded.Warnings.ToList(); // ReplaceGraph may add its own (missing Output...)
        _viewports.Clear();
        ReplaceGraph(loaded, warnings);
        _history.Reset(markSaved);
        return warnings;
    }

    /// <summary>The current state has been written to disk.</summary>
    public void MarkSaved() => _history.MarkSaved();

    // ---- undo / redo ----

    [RelayCommand(CanExecute = nameof(CanUndo))]
    private void Undo()
    {
        string? description = _history.UndoDescription;
        _history.Undo();
        StatusText = $"Undone: {description}.";
    }

    private bool CanUndo() => _history.CanUndo;

    [RelayCommand(CanExecute = nameof(CanRedo))]
    private void Redo()
    {
        string? description = _history.RedoDescription;
        _history.Redo();
        StatusText = $"Redone: {description}.";
    }

    private bool CanRedo() => _history.CanRedo;

    private void OnHistoryChanged(object? sender, EventArgs e)
    {
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(UndoText));
        OnPropertyChanged(nameof(RedoText));
    }

    /// <summary>
    /// Runs one user edit and records it as one undo step. A parameter burst still waiting in the
    /// history timer is recorded FIRST, as its own step, so the two never merge.
    /// </summary>
    private void Edit(string description, Action change)
    {
        _history.FlushPending();
        change();
        _history.Commit(description); // records nothing if the edit changed nothing (e.g. rejected wire)
    }

    /// <summary>
    /// A parameter may have rebuilt a node's ports (the Dataset node's class list): wires on ports that are gone are
    /// removed - in every graph, since an exposed parameter changes a node inside a closed group - and the level is
    /// shown again, so the node gets its new connectors. Part of the same undo step as the parameter change.
    /// </summary>
    private void RebuildChangedPorts()
    {
        // Cheap enough for every slider tick: one pass over the wires, and usually nothing to do.
        bool shownNodeChanged = Nodes.Any(n => n.PortsChanged);
        int removed = AllGraphs(_rootGraph).Sum(graph => graph.DisconnectMissingPorts().Count);
        if (!shownNodeChanged && removed == 0)
        {
            return;
        }
        StoreLevelLayout();
        ShowLevel(_path, selectIds: SelectedItems.Select(IdOf).ToHashSet(), storeCurrent: false);
        if (removed > 0)
        {
            StatusText = $"{removed} wire{(removed == 1 ? " was" : "s were")} removed: the port{(removed == 1 ? " is" : "s are")} gone.";
        }
    }

    /// <summary>The main graph and every group's inner graph, at any depth.</summary>
    private static IEnumerable<Graph> AllGraphs(Graph graph) =>
        graph.Nodes.OfType<GroupNode>().SelectMany(group => AllGraphs(group.Inner)).Prepend(graph);

    /// <summary>Nodify finished dragging nodes (ItemsDragCompletedCommand): the move is one undo step.</summary>
    [RelayCommand]
    private void NodesMoved() => _history.Commit("Move nodes");

    private void OnParameterChanged()
    {
        RebuildChangedPorts();
        RequestRefresh();
        _history.CommitLater("Change parameter"); // merged with the rest of the slider drag
        OnPropertyChanged(nameof(PickMarkers));    // typing a seed in the panel moves the cross in the preview
        OnPropertyChanged(nameof(PickBrushRadius)); // the brush circle follows the Brush radius slider
    }

    // ---- picking on the preview ----

    /// <summary>
    /// The preview reported a click / drag (ImageViewer.PickCommand): writes it into the selected node's
    /// parameters as ONE undo step. A point list (Region growing's seeds) also understands Shift (add a
    /// region) and Ctrl (remove the clicked region); for a single point or a box every pick replaces.
    /// </summary>
    /// <remarks>
    /// A struct parameter: CanExecute(null) is false, so a binding glitch that passes nothing cannot write zeros.
    /// </remarks>
    [RelayCommand]
    private void PickOnPreview(ImagePick picked)
    {
        if (ActivePick is not { } pick || SelectedNode is not { } node)
        {
            return;
        }
        if (pick.Shape == PickShape.Strokes)
        {
            PaintStroke(pick, node, picked);
            return;
        }
        var region = new PickRegion(picked.Region.X, picked.Region.Y, picked.Region.Width, picked.Region.Height);
        IReadOnlyList<PickRegion> current = pick.Read(node.Node);

        switch (pick.IsPointList ? picked.Action : PickAction.Replace)
        {
            case PickAction.Add when IsSelected(region):
                // A seed inside an area that is already selected changes nothing visible - it would only
                // pile up crosses on the same spot.
                StatusText = "Already selected - Shift+click outside the orange area to add a region.";
                break;

            case PickAction.Add:
                WritePick("Add region", pick, node, [.. current, region]);
                break;

            case PickAction.Remove:
                RemovePickedRegion(pick, node, current, region);
                break;

            default:
                WritePick(pick.Shape == PickShape.Rectangle ? "Pick box" : "Pick point", pick, node, [region]);
                break;
        }
    }

    /// <summary>
    /// Ctrl + click: removes the region under the click - every seed lying in the clicked orange area (the
    /// seeds that grew it together). Found in the mask shown over the preview, so what disappears is exactly
    /// what the user sees and clicked. Also the last region: then nothing is selected and the node asks for
    /// a new click.
    /// </summary>
    private void RemovePickedRegion(PickDescriptor pick, NodeViewModel node, IReadOnlyList<PickRegion> current,
        PickRegion clicked)
    {
        List<int> hits = _overlayMask is { } mask
            ? MaskComponents.PointsInComponentAt(mask, clicked.X, clicked.Y, current.Select(p => (p.X, p.Y)).ToList())
            : [];
        if (hits.Count == 0)
        {
            StatusText = "Ctrl+click inside an orange region to remove it.";
            return;
        }
        WritePick("Remove region", pick, node, current.Where((_, index) => !hits.Contains(index)).ToList());
    }

    /// <summary>
    /// Draw mask: one drag = one stroke = one undo step, with the brush radius it was painted with. The path is thinned
    /// first (a slow drag reports every pixel; the thick line between fewer points covers the same area).
    /// </summary>
    private void PaintStroke(PickDescriptor pick, NodeViewModel node, ImagePick picked)
    {
        if (picked.Path is not { Count: > 0 } path)
        {
            return;
        }
        int radius = Math.Max(1, pick.BrushRadius(node.Node));
        bool erase = picked.Action == PickAction.Remove;
        IReadOnlyList<(int X, int Y)> points = MaskStrokes.Thin(path.Select(p => (p.X, p.Y)).ToList(), radius);
        Edit(erase ? "Erase mask" : "Paint mask", () =>
        {
            pick.AddStroke(node.Node, new MaskStroke(erase, radius, points));
            node.ReloadParameters();
            RequestRefresh();
        });
    }

    /// <summary>Writes a new pick as ONE undo step and lets the panel, the markers and the preview follow.</summary>
    private void WritePick(string description, PickDescriptor pick, NodeViewModel node, IReadOnlyList<PickRegion> regions) =>
        Edit(description, () =>
        {
            pick.Write(node.Node, regions);
            node.ReloadParameters(); // written behind the panel's back: let it show the new values
            OnPropertyChanged(nameof(PickMarkers));
            RequestRefresh();
        });

    /// <summary>Is this pixel already in the orange (selected) area shown over the preview?</summary>
    private bool IsSelected(PickRegion pixel) =>
        _overlayMask is { } mask
        && pixel.X >= 0 && pixel.Y >= 0 && pixel.X < mask.Width && pixel.Y < mask.Height
        && mask.At<byte>(pixel.Y, pixel.X) != 0;

    partial void OnIsPickingChanged(bool value)
    {
        NotifyPickChanged();
        RequestRefresh(); // the preview switches between the node's result and its input
    }

    /// <summary>Everything that depends on the selected node's pick and on the Pick toggle.</summary>
    private void NotifyPickChanged()
    {
        OnPropertyChanged(nameof(CanPick));
        OnPropertyChanged(nameof(PreviewPickMode));
        OnPropertyChanged(nameof(PickMarkers));
        OnPropertyChanged(nameof(PreviewHint));
        OnPropertyChanged(nameof(PickBrushRadius));
    }

    /// <summary>Snapshot for the history: the document with ABSOLUTE paths, as a JSON string.</summary>
    private string CaptureSnapshot() =>
        JsonSerializer.Serialize(CaptureDocument(projectDirectory: null), GraphJsonOptions.Instance);

    private void RestoreSnapshot(string snapshot)
    {
        // Keep the selection across undo/redo: the restored nodes and frames have the same ids. The open group
        // too: undo inside a group stays inside it (as long as the group still exists in the restored state).
        HashSet<Guid> selected = SelectedItems.Select(IdOf).ToHashSet();
        GraphDocument document = JsonSerializer.Deserialize<GraphDocument>(snapshot, GraphJsonOptions.Instance)!;
        GraphLoadResult restored = GraphSerializer.FromDocument(document, _registry, projectDirectory: null);
        // The snapshot is a whole new graph: without this, every node would be new to the cache and the whole graph
        // would be computed again. Nodes the undo did not change keep their version - and their cached results.
        GraphSerializer.KeepUnchangedVersions(restored.Graph, _rootGraph, _registry);
        ReplaceGraph(restored, selectIds: selected, path: _path.Select(group => group.Id).ToList(), keepDisplay: true);
    }

    // ---- adding nodes ----

    /// <summary>
    /// Adds a palette entry's node (a node type, or a saved Python node) in the visible part of the canvas (palette
    /// button / double-click).
    /// </summary>
    public void AddNode(PaletteItemViewModel item) => AddNodeInView(item.DisplayName, item.Create());

    /// <summary>Adds <paramref name="node"/> in the visible part of the canvas, as one undo step.</summary>
    private void AddNodeInView(string name, Node node)
    {
        // Cascade new nodes a little, so several added in a row do not hide each other.
        double offset = 40 + 30 * (Nodes.Count() % 8);
        Edit($"Add {name}", () => AddNode(node, ViewportLocation + new Point(offset + 200, offset)));
    }

    /// <summary>Context menu: adds the node exactly where the user right-clicked.</summary>
    [RelayCommand]
    private void AddNodeAtMenuLocation(NodeDescriptor descriptor) =>
        Edit($"Add {descriptor.DisplayName}", () => AddNode(descriptor.Create(), MenuLocation));

    /// <summary>"Open image": reuse the selected Load node, or the first empty one, or create a new one.</summary>
    public void OpenImage(string path) => Edit("Open image", () =>
    {
        NodeViewModel loadNode = SelectedNode?.Node is LoadImageNode
            ? SelectedNode
            : Nodes.FirstOrDefault(n => n.Node is LoadImageNode { FilePath: null })
              ?? AddNode(new LoadImageNode(), ViewportLocation + new Point(60, 80));

        ((LoadImageNode)loadNode.Node).FilePath = path;
        loadNode.ReloadParameters(); // the path was set behind the panel's back
        RequestRefresh();
    });

    private NodeViewModel AddNode(Node node, Point location)
    {
        _graph.AddNode(node);
        NodeViewModel viewModel = CreateNodeViewModel(node, location);
        CanvasItems.Add(viewModel);

        SelectedItems.Clear();
        SelectedItems.Add(viewModel);

        RequestRefresh();
        return viewModel;
    }

    private NodeViewModel CreateNodeViewModel(Node node, Point location)
    {
        // A reroute point gets its own ViewModel type: the view draws it as a dot (a DataTemplate per type).
        NodeViewModel viewModel = node is RerouteNode
            ? new RerouteViewModel(node, _registry.GetDescriptor(node), location, _dialogs, OnParameterChanged,
                ExportImageCommand, OpenComparisonCommand)
            : new NodeViewModel(node, _registry.GetDescriptor(node), location, _dialogs, OnParameterChanged,
                ExportImageCommand, OpenComparisonCommand);
        foreach (ParameterViewModel parameter in viewModel.Parameters)
        {
            parameter.MenuFactory = BuildParameterMenu; // "Show on the group" (EditorViewModel.Groups.cs)
        }
        viewModel.PreviewChosen = ChoosePreview;
        if (node is GroupNode group)
        {
            viewModel.AppendParameters(ExposedParameters(group));
        }
        if (viewModel.IsPython)
        {
            viewModel.Isolation = _pythonIsolation;
            viewModel.PythonCodeChanged = CheckPythonPackages;
            viewModel.InstallPackages = node => _pythonSettings.Show(node.PackagesToInstall);
            CheckPythonPackages(viewModel);
            foreach (CodeParameterViewModel code in viewModel.Parameters.OfType<CodeParameterViewModel>())
            {
                code.OpenEditor = parameter => OpenPythonCodeEditorAsync(viewModel, parameter);
            }
        }
        foreach (AnnotationCorrectionsParameterViewModel corrections in viewModel.Parameters.OfType<AnnotationCorrectionsParameterViewModel>())
        {
            corrections.OpenReview = OpenDatasetReviewAsync;
        }
        return viewModel;
    }

    /// <summary>A palette entry was dropped on the canvas at <paramref name="location"/> (canvas coordinates).</summary>
    public void AddNodeAt(PaletteItemViewModel item, Point location) =>
        Edit($"Add {item.DisplayName}", () => AddNode(item.Create(), location));

    /// <summary>
    /// Files / folders dropped on the canvas from the system (Explorer, Finder): every image becomes a Load image
    /// node, every folder an Image folder node, laid out from the drop point - all in ONE undo step.
    /// Dropped ONTO a Load image (or Image folder) node, a single image (folder) replaces what that node reads.
    /// </summary>
    /// <param name="paths">Local paths of the dropped items (the view already left out those without one).</param>
    /// <param name="location">Drop point in canvas coordinates.</param>
    /// <param name="target">The node under the drop point, if any.</param>
    public void DropFiles(IReadOnlyList<string> paths, Point location, NodeViewModel? target)
    {
        List<string> folders = paths.Where(System.IO.Directory.Exists).ToList();
        List<string> images = paths.Where(p => System.IO.File.Exists(p) && ImageFile.HasImageExtension(p)).ToList();
        List<string> videos = paths.Where(p => System.IO.File.Exists(p) && VideoFile.HasVideoExtension(p)).ToList();
        int skipped = paths.Count - folders.Count - images.Count - videos.Count;

        // Onto a Video node: it plays that video from now on.
        if (target is { Node: VideoNode videoNode } && videos.Count == 1 && folders.Count == 0 && images.Count == 0)
        {
            Edit("Choose video", () => { videoNode.FilePath = videos[0]; target.ReloadParameters(); RequestRefresh(); });
            StatusText = $"'{target.Title}' now reads {System.IO.Path.GetFileName(videos[0])}.";
            return;
        }

        // Onto an input node: swap what it reads instead of adding a new node next to it.
        if (target is { Node: LoadImageNode load } && images.Count == 1 && folders.Count == 0)
        {
            Edit("Open image", () => { load.FilePath = images[0]; target.ReloadParameters(); RequestRefresh(); });
            StatusText = $"'{target.Title}' now reads {System.IO.Path.GetFileName(images[0])}.";
            return;
        }
        if (target is { Node: ImageFolderNode folderNode } && folders.Count == 1 && images.Count == 0)
        {
            Edit("Choose image folder", () => { folderNode.Folder = folders[0]; target.ReloadParameters(); RequestRefresh(); });
            StatusText = $"'{target.Title}' now reads the folder {System.IO.Path.GetFileName(folders[0])}.";
            return;
        }

        int count = folders.Count + images.Count + videos.Count;
        if (count == 0)
        {
            StatusText = paths.Any(p => p.EndsWith($".{FileDialogService.ProjectExtension}", StringComparison.OrdinalIgnoreCase))
                ? "Projects are opened with File > Open project (Ctrl+O)."
                : "Only images, videos and folders can be dropped on the canvas.";
            return;
        }

        Edit(count == 1 ? "Drop file" : $"Drop {count} files", () =>
        {
            // A simple grid from the drop point: 4 nodes per row, roughly one node size apart.
            const int PerRow = 4;
            const double ColumnStep = 240, RowStep = 260;
            var added = new List<NodeViewModel>();
            int index = 0;
            foreach (Node node in folders.Select(f => (Node)new ImageFolderNode { Folder = f })
                         .Concat(videos.Select(v => new VideoNode { FilePath = v }))
                         .Concat(images.Select(i => new LoadImageNode { FilePath = i })))
            {
                var at = new Point(location.X + index % PerRow * ColumnStep, location.Y + index / PerRow * RowStep);
                added.Add(AddNode(node, at));
                index++;
            }
            // AddNode selects only the node it has just added: select all of them, to move them together.
            SelectedItems.Clear();
            foreach (NodeViewModel node in added)
            {
                SelectedItems.Add(node);
            }
        });
        StatusText = skipped == 0
            ? $"Added {count} node{(count == 1 ? "" : "s")}."
            : $"Added {count} node{(count == 1 ? "" : "s")}; skipped {skipped} item{(skipped == 1 ? "" : "s")} that {(skipped == 1 ? "is" : "are")} not an image or a folder.";
    }

    // ---- exporting images ----

    /// <summary>
    /// Saves the full-resolution image of <paramref name="node"/> - or, without a parameter (menu),
    /// of whatever the preview shows: the selected node, or the Output when nothing is selected.
    /// </summary>
    /// <remarks>
    /// The image is requested from the evaluation session again instead of being kept around: the
    /// cache makes that request cheap (nothing is recomputed unless something changed), and keeping a
    /// full-resolution copy of every preview "just in case" would waste a lot of memory.
    /// </remarks>
    [RelayCommand]
    private async Task ExportImageAsync(NodeViewModel? node)
    {
        NodeViewModel target = node ?? SelectedNode ?? _outputNode;
        if (PreviewSourceOf(target) is not { } source)
        {
            StatusText = $"'{target.Title}' has no image to export.";
            return;
        }

        string? path = await _dialogs.SaveImageAsync($"{(target.IsOutput ? "output" : target.Title)}.png");
        if (path is null)
        {
            return;
        }

        try
        {
            using EvaluationReport? report = await _session.EvaluateAsync(_rootGraph, source);
            if (report?.GetFullResolution(source) is not { } image)
            {
                StatusText = report is null
                    ? "Export interrupted by another update - please try again."
                    : $"Nothing to export: '{target.Title}' did not produce an image ({report.GetOutcome(source.NodeId)?.Message}).";
                return;
            }

            // Encoding a large PNG/TIFF takes noticeable time: do it on the thread pool, not the UI thread.
            await Task.Run(() => ImageFile.Save(image, path));
            StatusText = $"Exported {System.IO.Path.GetFileName(path)}.";
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException
                                       or NotSupportedException or InvalidOperationException)
        {
            StatusText = $"Cannot export: {ex.Message}";
            AppLog.Warning("Export image failed", ex);
        }
        finally
        {
            // Our request replaced any evaluation that was running; let the previews catch up.
            RequestRefresh();
        }
    }

    /// <summary>Puts the previewed image on the system clipboard (button above the preview, Ctrl+Shift+C).</summary>
    /// <remarks>
    /// <para>
    /// The clipboard gets its OWN bitmap, not <see cref="Preview"/>: the preview's bitmap is disposed at the
    /// next re-evaluation, but on Linux and macOS the clipboard reads the image only when another program
    /// pastes - possibly much later. The copy is freed when the next one replaces it on the clipboard.
    /// </para>
    /// <para>
    /// Converted on the UI thread on purpose (tens of ms for a big photo, once per click): on the thread pool,
    /// a refresh finishing meanwhile could dispose <c>_previewImage</c> while it is being read.
    /// It copies what the preview shows: label maps coloured, masks as black and white.
    /// </para>
    /// </remarks>
    [RelayCommand(CanExecute = nameof(CanCopyPreviewImage))]
    private async Task CopyPreviewImageAsync()
    {
        if (_previewImage is not { } image)
        {
            return;
        }
        Bitmap copy = MatBitmapConverter.ToBitmap(image);
        try
        {
            await _systemClipboard.SetImageAsync(copy);
        }
        // Any exception: what can fail is platform-specific (on Windows e.g. "clipboard in use by another
        // program"), and a failed copy is not worth more than a message.
        catch (Exception ex)
        {
            copy.Dispose();
            StatusText = $"Cannot copy the image: {ex.Message}";
            AppLog.Warning("Copy image failed", ex);
            return;
        }
        _clipboardImage?.Dispose(); // no longer on the clipboard - the new copy replaced it
        _clipboardImage = copy;
        StatusText = $"Copied the preview image ({copy.PixelSize.Width} × {copy.PixelSize.Height}) to the clipboard.";
    }

    private bool CanCopyPreviewImage() => _previewImage is not null;

    /// <summary>
    /// One submenu per category, one entry per node type. Every entry runs the same command with its
    /// NodeDescriptor as the parameter. (Instance method: it needs the generated command property.)
    /// </summary>
    private IReadOnlyList<MenuItemViewModel> BuildCanvasMenu(NodeRegistry registry) =>
        new[]
        {
            new MenuItemViewModel("Search nodes...  (Space)", command: OpenQuickAddAtMenuLocationCommand,
                toolTip: "Type a few letters of a node's name, its initials (\"cc\") or its category; Enter adds it here"),
            new MenuItemViewModel("Arrange nodes  (Ctrl+L)", command: ArrangeNodesCommand,
                toolTip: "Lays out the selected nodes - or all of them when fewer than two are selected - in columns along the data flow"),
            new MenuItemViewModel("Add frame (around the selected nodes)", command: AddFrameCommand),
            new MenuItemViewModel("Add comment...", command: NewCommentCommand,
                toolTip: "A note on the canvas - Info, Todo, Warning, Important, Success or Wrong; it computes nothing"),
            new MenuItemViewModel("Paste", command: PasteAtMenuLocationCommand),
            new MenuItemViewModel("Insert template", BuildTemplateItems(InsertTemplateAtMenuLocationCommand)),
            new MenuItemViewModel("Export to Python...  (Ctrl+Shift+E)", command: ExportPythonCommand,
                toolTip: "The selected nodes - or, with nothing selected, everything shown - as a Python script"),
            new MenuItemViewModel("-") // Avalonia shows a MenuItem whose Header is "-" as a separator
        }
        .Concat(registry.Nodes
            .Where(d => d.NodeType != typeof(OutputNode) && !d.IsHidden) // Output and groups: created by the editor
            .GroupBy(d => d.Category)                     // registry order is already by category, name
            .Select(category => new MenuItemViewModel(category.Key,
                category.Select(d => new MenuItemViewModel(d.DisplayName,
                    command: AddNodeAtMenuLocationCommand, commandParameter: d)).ToList())))
        .ToList();

    // ---- connecting ----

    /// <summary>Called when a wire is dropped on a connector (see PendingConnectionViewModel).</summary>
    public void Connect(ConnectorViewModel first, ConnectorViewModel second) =>
        Edit("Connect", () => ConnectCore(first, PartnerOf(first, second)));

    /// <summary>
    /// A reroute point is ONE dot made of two connectors on top of each other; the topmost (its output) gets the
    /// mouse. A wire from an output dropped there means its INPUT: this picks the connector that fits the other end.
    /// </summary>
    private static ConnectorViewModel PartnerOf(ConnectorViewModel other, ConnectorViewModel target) =>
        target.Node is RerouteViewModel point && target.IsInput == other.IsInput
            ? target.IsInput ? point.Output : point.Input
            : target;

    private void ConnectCore(ConnectorViewModel first, ConnectorViewModel second)
    {
        // The user may drag in either direction: from an output to an input or the other way round.
        if (first.IsInput == second.IsInput)
        {
            StatusText = "Connect an output to an input.";
            return;
        }
        (ConnectorViewModel output, ConnectorViewModel input) = first.IsInput ? (second, first) : (first, second);

        // Onto the "+" of a group's connection point: a new port of the group (EditorViewModel.Groups.cs).
        if (output.IsAddPort || input.IsAddPort)
        {
            ConnectThroughNewPort(output, input);
            return;
        }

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
        RefreshConnectors();
        RequestRefresh();
    }

    /// <summary>
    /// A wire is being dragged from <paramref name="source"/>: grey out every connector that could not
    /// accept it. Uses the same Core check as the real connection (Graph.CanConnect).
    /// </summary>
    public void BeginConnectionDrag(ConnectorViewModel source)
    {
        foreach (ConnectorViewModel connector in AllConnectors())
        {
            if (connector == source)
            {
                continue;
            }
            // Both directions of feedback: grey out what cannot take the wire, put a halo on what can.
            bool compatible = CanConnect(source, connector);
            connector.IsDimmed = !compatible;
            connector.IsHighlighted = compatible;
        }
    }

    public void EndConnectionDrag()
    {
        foreach (ConnectorViewModel connector in AllConnectors())
        {
            connector.IsDimmed = false;
            connector.IsHighlighted = false;
        }
    }

    private bool CanConnect(ConnectorViewModel a, ConnectorViewModel b)
    {
        b = PartnerOf(a, b);
        if (a.IsInput == b.IsInput)
        {
            return false;
        }
        (ConnectorViewModel output, ConnectorViewModel input) = a.IsInput ? (b, a) : (a, b);
        if (output.IsAddPort || input.IsAddPort)
        {
            return CanConnectThroughNewPort(output, input);
        }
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
        Edit("Disconnect", () =>
        {
            foreach (ConnectionViewModel connection in Connections.Where(c => c.Source == connector || c.Target == connector).ToList())
            {
                _graph.Disconnect(connection.Model);
                Connections.Remove(connection);
            }
            RefreshConnectors();
            RequestRefresh();
        });
    }

    // ---- deleting ----

    // Disabled when only the Output node (which cannot be deleted) or nothing is selected.
    [RelayCommand(CanExecute = nameof(CanDeleteSelection))]
    private void DeleteSelection() => Edit("Delete", () =>
    {
        if (SelectedNodes.Any(n => n.IsOutput))
        {
            StatusText = "The Output node cannot be deleted.";
        }
        else if (SelectedNodes.Any(n => n.IsConnectionPoint))
        {
            StatusText = "A group's input and output cannot be deleted; Ungroup removes the whole group.";
        }
        DeleteItems(SelectedNodes.ToList(), SelectedItems.OfType<FrameViewModel>().ToList());
    });

    /// <summary>Removes nodes (never the Output node) with their wires, and frames. Used by Delete and Cut.</summary>
    private void DeleteItems(IReadOnlyList<NodeViewModel> nodes, IReadOnlyList<FrameViewModel> frames)
    {
        // Deleted reroute points dissolve: the wire stays, only the point goes (worked out before anything is removed).
        List<(ConnectorViewModel Source, ConnectorViewModel Target)> keep = WiresThroughDeletedReroutes(nodes);

        foreach (FrameViewModel frame in frames)
        {
            SelectedItems.Remove(frame);
            CanvasItems.Remove(frame);
        }
        foreach (NodeViewModel node in nodes.Where(n => !n.IsProtected))
        {
            _graph.RemoveNode(node.Node.Id); // Core removes the node's connections too...
            RemoveConnectionViewModels(c => c.Source.Node == node || c.Target.Node == node); // ...and so do we
            SelectedItems.Remove(node);
            CanvasItems.Remove(node);
            node.Dispose();
        }
        foreach ((ConnectorViewModel source, ConnectorViewModel target) in keep)
        {
            ConnectCore(source, target);
        }
        RefreshConnectors();
        RequestRefresh();
    }

    private bool CanDeleteSelection() => SelectedItems.Any(item => item is FrameViewModel or NodeViewModel { IsProtected: false });

    // ---- frames ----

    /// <summary>
    /// Canvas menu "Add frame": around the selected nodes (with room for the header), or - with nothing
    /// selected - an empty frame where the menu was opened.
    /// </summary>
    [RelayCommand]
    private void AddFrame() => Edit("Add frame", () =>
    {
        // Padding: free space between the nodes and every edge of the frame, so the nodes can still be
        // moved a little without sticking out. Header: room for the title bar ABOVE the top padding.
        // (Shared with inserted templates: EditorViewModel.Templates.cs.)
        const double Padding = FramePadding, Header = FrameHeader;
        var frame = new FrameViewModel(Guid.NewGuid(), FrameResizedCommand);
        if (SelectionBounds is { } bounds && SelectedNodes.Any())
        {
            frame.Location = new Point(bounds.X - Padding, bounds.Y - Padding - Header);
            // The size is the WHOLE frame, header included (GroupingNode.ActualSize), so it includes the header
            // height too.
            frame.Size = new Size(bounds.Width + 2 * Padding, bounds.Height + 2 * Padding + Header);
            frame.Title = "Stage";
        }
        else
        {
            frame.Location = MenuLocation;
        }

        // Insert BEFORE the first node: frames are created and drawn first, under the nodes.
        int firstNode = CanvasItems.TakeWhile(item => item is FrameViewModel).Count();
        CanvasItems.Insert(firstNode, frame);
    });

    /// <summary>Title, comment and colour from the edit dialog (the view opens it on double-click).</summary>
    public void EditFrame(FrameViewModel frame, string title, string text, FrameColor color) => Edit("Edit frame", () =>
    {
        frame.Title = title;
        frame.Text = text;
        frame.Color = color;
    });

    // ---- comments (a kind of frame: CommentViewModel) ----

    /// <summary>
    /// Opens the comment dialog for a new comment - set by the view, which owns the dialogs. OK there adds it
    /// (<see cref="AddComment"/>); Cancel leaves the canvas as it was.
    /// </summary>
    public Action<CommentViewModel>? NewCommentRequested { get; set; }

    /// <summary>Canvas menu "Add comment...": a new comment where the user right-clicked, filled in by the dialog.</summary>
    [RelayCommand]
    private void NewComment()
    {
        var comment = new CommentViewModel(Guid.NewGuid(), FrameResizedCommand, DateTimeOffset.UtcNow) { Location = MenuLocation };
        if (NewCommentRequested is { } ask)
        {
            ask(comment);
        }
        else
        {
            AddComment(comment, comment.Kind, comment.Title, comment.Text); // no view (tests): add it as it is
        }
    }

    /// <summary>The dialog's OK for a new comment: one undo step.</summary>
    public void AddComment(CommentViewModel comment, CommentKind kind, string title, string text) => Edit("Add comment", () =>
    {
        comment.Kind = kind;
        comment.Title = title;
        comment.Text = text;
        // With the frames, before the first node: drawn over the frames that are already there, under the nodes.
        CanvasItems.Insert(CanvasItems.TakeWhile(item => item is FrameViewModel).Count(), comment);
    });

    /// <summary>Kind, title and text from the dialog (double-click or the comment's menu).</summary>
    public void EditComment(CommentViewModel comment, CommentKind kind, string title, string text) => Edit("Edit comment", () =>
    {
        comment.Kind = kind;
        comment.Title = title;
        comment.Text = text;
    });

    /// <summary>Frame context menu: removes the frame but keeps the nodes inside it. Also deletes a comment.</summary>
    [RelayCommand]
    private void DeleteFrame(FrameViewModel frame) => Edit(frame is CommentViewModel ? "Delete comment" : "Delete frame", () =>
    {
        SelectedItems.Remove(frame);
        CanvasItems.Remove(frame);
    });

    /// <summary>GroupingNode.ResizeCompletedCommand: the finished resize is one undo step.</summary>
    [RelayCommand]
    private void FrameResized() => _history.Commit("Resize frame");

    private static Guid IdOf(CanvasItemViewModel item) => item switch
    {
        NodeViewModel node => node.Node.Id,
        FrameViewModel frame => frame.Id,
        _ => Guid.Empty
    };

    // ---- replacing the whole graph (New, Open, Undo, Redo) ----

    /// <summary>"Load image -> Output", already wired, so opening an image shows it at once.</summary>
    private static GraphLoadResult CreateDefaultGraph()
    {
        var graph = new Graph();
        var load = graph.AddNode(new LoadImageNode());
        var output = graph.AddNode(new OutputNode());
        graph.Connect(load.Id, LoadImageNode.OutputPort, output.Id, OutputNode.InputPort);

        var positions = new Dictionary<Guid, NodePosition>
        {
            [load.Id] = new(DefaultLoadPosition.X, DefaultLoadPosition.Y),
            [output.Id] = new(DefaultOutputPosition.X, DefaultOutputPosition.Y)
        };
        return new GraphLoadResult(graph, positions, []);
    }

    /// <summary>
    /// Throws away all canvas ViewModels and builds new ones for <paramref name="loaded"/>.
    /// The single place where a whole graph is swapped, so New, Open, Undo and Redo all behave alike.
    /// </summary>
    /// <param name="path">
    /// Ids of the groups to open, from the outermost (undo inside a group stays there). Missing groups end the
    /// path early; null = the main graph.
    /// </param>
    /// <param name="keepDisplay">
    /// Undo / redo: the new ViewModels show the old ones' thumbnails and numbers until the next evaluation arrives,
    /// instead of every node going blank for a moment. Not for opening a project: the same ids there may hold
    /// something else.
    /// </param>
    private void ReplaceGraph(GraphLoadResult loaded, List<string>? warnings = null, IReadOnlySet<Guid>? selectIds = null,
        IReadOnlyList<Guid>? path = null, bool keepDisplay = false)
    {
        _rootGraph = loaded.Graph;
        // The layout of EVERY level - the canvas shows one of them at a time (EditorViewModel.Groups.cs).
        _positions = new Dictionary<Guid, NodePosition>(loaded.Positions);
        _frames = loaded.GroupFrames.ToDictionary(pair => pair.Key, pair => pair.Value.ToList());
        _frames[RootLevel] = loaded.Frames.ToList();
        OutputNode output = EnsureSingleOutput(_rootGraph, _positions, warnings ?? []);

        // The canvas ViewModels are disposed by ShowLevel; the old Output's only if it is not on the canvas
        // (a group was open). "?.": in the constructor there is none yet.
        if (_outputNode is not null && !CanvasItems.Contains(_outputNode))
        {
            _outputNode.Dispose();
        }
        NodePosition p = _positions.GetValueOrDefault(output.Id);
        NodeViewModel? previousOutput = _outputNode;
        _outputNode = CreateNodeViewModel(output, new Point(p.X, p.Y));
        if (keepDisplay && previousOutput?.Node.Id == output.Id)
        {
            _outputNode.TakeDisplayFrom(previousOutput); // the old one is disposed below or by ShowLevel
        }

        ShowLevel(ResolvePath(path), selectIds, storeCurrent: false, keepDisplay);
    }

    /// <summary>
    /// The editor rule "exactly one Output" applied to a loaded graph: add one if missing (e.g. a hand
    /// written file), drop extra ones. The graph itself allows any number (see OutputNode).
    /// </summary>
    private static OutputNode EnsureSingleOutput(Graph graph, Dictionary<Guid, NodePosition> positions, List<string> warnings)
    {
        List<OutputNode> outputs = graph.Nodes.OfType<OutputNode>().ToList();
        if (outputs.Count == 0)
        {
            OutputNode added = graph.AddNode(new OutputNode());
            positions[added.Id] = new NodePosition(DefaultOutputPosition.X, DefaultOutputPosition.Y);
            warnings.Add("The project had no Output node; one was added.");
            return added;
        }
        foreach (OutputNode extra in outputs.Skip(1))
        {
            graph.RemoveNode(extra.Id);
            warnings.Add("The project had more than one Output node; extra ones were removed.");
        }
        return outputs[0];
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

    /// <summary>
    /// After any change of the wires: recomputes every connector's "has a wire" flag and the CURRENT type
    /// of every output (an output that follows its input may have changed type, e.g. a blur that now
    /// gets a colour image). Wire colours follow automatically: they bind to the source's TypeName.
    /// Simple full recomputation - cheap for tens of nodes, and impossible to forget a case.
    /// </summary>
    private void RefreshConnectors()
    {
        foreach (NodeViewModel node in Nodes)
        {
            foreach (ConnectorViewModel connector in node.Inputs.Concat(node.Outputs))
            {
                connector.IsConnected = Connections.Any(c => c.Source == connector || c.Target == connector);
            }
        }
        // The type that REALLY flows, from the expanded main graph: inside a group a node's type depends on what
        // enters the group from outside, which the group's own graph alone cannot know.
        GraphSnapshot snapshot = _rootGraph.CreateSnapshot();
        foreach (ConnectorViewModel output in Nodes.SelectMany(n => n.Outputs).Where(c => !c.IsAddPort))
        {
            output.TypeName = ActualType(new OutputRef(output.Node.Node.Id, output.Port.Id), snapshot).ToString();
        }
    }

    private void OnSelectedItemsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        // The most recently selected NODE is "the" selected one (parameters, preview); frames have none.
        SelectedNode = SelectedNodes.LastOrDefault();

        // Commands that act on the selection may have become (un)available: let buttons/menus re-ask.
        CopySelectionCommand.NotifyCanExecuteChanged();
        CutSelectionCommand.NotifyCanExecuteChanged();
        DuplicateSelectionCommand.NotifyCanExecuteChanged();
        DeleteSelectionCommand.NotifyCanExecuteChanged();
        SaveSelectionAsTemplateCommand.NotifyCanExecuteChanged();
        ToggleBypassCommand.NotifyCanExecuteChanged();
        GroupSelectionCommand.NotifyCanExecuteChanged();
        UngroupSelectionCommand.NotifyCanExecuteChanged();
        OpenGroupCommand.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// The eye next to an output: the node's thumbnail - and the big preview while the node is selected - show that
    /// output. Saved with the project and one undo step, like moving a node; nothing is recomputed (the thumbnails of
    /// all outputs are in every report already).
    /// </summary>
    private void ChoosePreview(NodeViewModel node, string portId)
    {
        // The first image output is the default: stored as null, so the file stays as it was for most nodes.
        string? first = node.Node.Outputs.FirstOrDefault(p => p.Type is not (PortType.Number or PortType.Table))?.Id;
        string? chosen = portId == first ? null : portId;
        if (node.Node.PreviewOutputId == chosen)
        {
            return;
        }
        string name = node.Node.FindOutput(portId)?.DisplayName ?? portId;
        Edit($"Preview '{name}' of {node.Title}", () =>
        {
            node.Node.PreviewOutputId = chosen;
            node.RefreshPreviewOutput();
            RequestRefresh();
        });
    }

    partial void OnSelectedNodeChanged(NodeViewModel? value)
    {
        RequestRefresh(); // other full-res preview
        OnPropertyChanged(nameof(IsTableShown));
        OnPropertyChanged(nameof(CanToggleTable));
        NotifyPickChanged();
    }

    partial void OnPreviewChanged(Bitmap? oldValue, Bitmap? newValue)
    {
        // The replaced bitmap is kept for the next preview (one spare is enough); anything else is disposed.
        if (oldValue is WriteableBitmap spare && !ReferenceEquals(oldValue, newValue))
        {
            _sparePreview?.Dispose();
            _sparePreview = spare;
        }
        else if (!ReferenceEquals(oldValue, newValue))
        {
            oldValue?.Dispose();
        }
    }

    partial void OnPreviewOverlayChanged(Bitmap? oldValue, Bitmap? newValue) => oldValue?.Dispose();

    partial void OnHoveredPixelChanged(PixelPoint? value) => UpdatePixelInfo();

    /// <summary>Shows a new preview image; the previous image and bitmap are disposed.</summary>
    private void SetPreview(Mat? image, Bitmap? bitmap, PortType? type)
    {
        Mat? previous = _previewImage;
        _previewImage = image;
        _previewType = type;
        Preview = bitmap; // OnPreviewChanged disposes the previous bitmap
        previous?.Dispose();
        CopyPreviewImageCommand.NotifyCanExecuteChanged(); // there may be an image to copy now (or no more)

        PreviewInfo = image is null || type is null
            ? ""
            : $"{image.Width} × {image.Height} · {PortTypeStyle.DisplayName(type.Value)}";
        // The mouse may stand still over the preview while the image under it changes (slider moved).
        UpdatePixelInfo();
    }

    private void UpdatePixelInfo()
    {
        PixelInfo = _previewImage is { } image && HoveredPixel is { } p && p.X < image.Width && p.Y < image.Height
            ? $"x {p.X}, y {p.Y}:  {PixelInspector.Describe(image, p.X, p.Y, _previewType)}"
            : "";
    }

    /// <summary>
    /// What a node's thumbnail / the preview shows: its own first image output, or - for the Output
    /// node - the output wired into it, looked up in the graph.
    /// </summary>
    private OutputRef? PreviewSourceOf(NodeViewModel node)
    {
        // Output (main graph) and a group's output point (the level shown) have no outputs of their own: they
        // show what is wired into them - for the group output point, into its first connected input.
        Connection? feeding = node.Node switch
        {
            OutputNode => _rootGraph.GetInputConnection(node.Node.Id, OutputNode.InputPort),
            GroupOutputNode point => point.Inputs.Select(input => _graph.GetInputConnection(point.Id, input.Id)).FirstOrDefault(c => c is not null),
            _ => null
        };
        return node.IsOutput || node.Node is GroupOutputNode
            ? feeding is null ? null : new OutputRef(feeding.SourceNodeId, feeding.SourcePortId)
            : node.PreviewOutput;
    }

    /// <summary>
    /// What the big preview shows. Normally the selected node's image (<see cref="PreviewSourceOf"/>).
    /// While picking: the node's INPUT image - the picked coordinates refer to it - and, as an overlay, the
    /// node's own result if that is a mask (Region growing, GrabCut: the selected area in orange over the photo).
    /// </summary>
    private (OutputRef? Image, OutputRef? Overlay) MainPreviewSources()
    {
        NodeViewModel node = SelectedNode ?? _outputNode;
        if (ActivePick is not { } pick)
        {
            return (PreviewSourceOf(node), null);
        }
        // Picking on the node's OWN output (Notch filter: the spectrum) instead of its input, when it says so.
        OutputRef? image;
        if (pick.OutputPortId is { } ownImage)
        {
            image = new OutputRef(node.Node.Id, ownImage);
        }
        else
        {
            Connection? feeding = _graph.GetInputConnection(node.Node.Id, pick.InputPortId);
            image = feeding is null ? null : new OutputRef(feeding.SourceNodeId, feeding.SourcePortId);
        }
        OutputRef? overlay = pick.OverlayPortId is { } ownOverlay
            ? new OutputRef(node.Node.Id, ownOverlay)
            : node.PreviewOutput is { } own && ActualType(own) == PortType.BinaryMask
                ? own
                : null;
        return (image, overlay);
    }

    /// <summary>
    /// Thread-pool part of a refresh: both bitmaps, or neither - if the second conversion fails, the first
    /// bitmap is disposed here instead of leaking (nobody else would ever get it).
    /// </summary>
    /// <param name="reuse">A bitmap that is not on screen (the spare): written into when the size fits; this method owns it.</param>
    private static (Bitmap? Image, Bitmap? Overlay) CreatePreviewBitmaps(Mat? image, Mat? overlay, WriteableBitmap? reuse)
    {
        Bitmap? bitmap = null;
        try
        {
            bitmap = image is null ? null : MatBitmapConverter.ToBitmap(image, reuse);
            if (!ReferenceEquals(bitmap, reuse))
            {
                reuse?.Dispose(); // another size: the spare is of no use any more
            }
            reuse = null; // from here on it is "bitmap" (or gone)
            return (bitmap, overlay is null ? null : MatBitmapConverter.ToMaskOverlay(overlay));
        }
        catch
        {
            bitmap?.Dispose();
            reuse?.Dispose();
            throw;
        }
    }

    // ---- evaluation ----

    /// <summary>Schedules ONE evaluation after the current UI work, however many times it is called.</summary>
    private void RequestRefresh() => QueueRefresh(liveFrame: false);

    /// <summary>Like <see cref="RequestRefresh"/>, for a new camera frame only (thumbnails and profile may wait).</summary>
    private void RequestLiveFrameRefresh() => QueueRefresh(liveFrame: true);

    /// <summary>
    /// The user is back in the window, perhaps from editing an image in another program: an evaluation, in which only
    /// nodes whose file changed compute again (<see cref="IFileSource"/>).
    /// </summary>
    public void CheckFiles() => RequestRefresh();

    private void QueueRefresh(bool liveFrame)
    {
        if (_refreshQueued)
        {
            // Already queued: it stays a live-frame refresh only if every request was one. An edit made at the
            // same moment needs the full update.
            _queuedIsLiveFrame &= liveFrame;
            return;
        }
        _refreshQueued = true;
        _queuedIsLiveFrame = liveFrame;
        Dispatcher.UIThread.Post(() =>
        {
            _refreshQueued = false;
            _ = RefreshAsync(_queuedIsLiveFrame);
        }, DispatcherPriority.Background);
    }

    /// <param name="liveFrame">Only a new camera frame: the preview follows it, the thumbnails and the profile are
    /// updated a few times a second (see <see cref="LiveDetailsMilliseconds"/>).</param>
    private async Task RefreshAsync(bool liveFrame = false)
    {
        int generation = ++_refreshGeneration;
        try
        {
            // Nothing selected -> show the pipeline result (the Output node's input). Picking -> the node's input
            // plus its mask. Both requested in ONE evaluation, so they always belong together.
            (OutputRef? imageSource, OutputRef? overlaySource) = MainPreviewSources();
            PortType? previewType = imageSource is { } output ? ActualType(output) : null;
            var fullResolution = new List<OutputRef>(2);
            if (imageSource is { } imageRef)
            {
                fullResolution.Add(imageRef);
            }
            if (overlaySource is { } overlayRef)
            {
                fullResolution.Add(overlayRef);
            }
            // Open comparison windows want the two inputs of their Compare node in full size - in the SAME
            // evaluation, so the window always shows the state the preview shows.
            List<ComparisonRequest> comparisons = ComparisonRequests();
            fullResolution.AddRange(comparisons.SelectMany(c => c.Sources));
            // Read BEFORE the await: by the time the report arrives, the selection may have changed.
            string previewName = ActivePick is null
                ? SelectedNode?.Title ?? "Output"
                : ActivePick.OutputPortId is { } ownOutput
                    ? $"{SelectedNode?.Node.Outputs.FirstOrDefault(p => p.Id == ownOutput)?.DisplayName.ToLowerInvariant()} of {SelectedNode?.Title}"
                    : $"input of {SelectedNode?.Title}";

            // Always the MAIN graph, also while a group is open: the group's content gets its data from outside.
            using EvaluationReport? report = await _session.EvaluateAsync(_rootGraph, fullResolution);
            if (report is null)
            {
                return; // replaced by a newer request
            }

            // A live camera: every node's thumbnail and the profile's table at 30 frames per second would create
            // controls and bitmaps faster than anybody can look at them. A few times a second is still "live".
            bool details = !liveFrame || Environment.TickCount64 - _lastLiveDetails >= LiveDetailsMilliseconds;
            if (details)
            {
                _lastLiveDetails = Environment.TickCount64;
            }
            foreach (NodeViewModel node in Nodes)
            {
                node.Apply(report, PreviewSourceOf(node), thumbnail: details);
            }
            if (details)
            {
                UpdateProfile(report); // the Profile tab follows every evaluation (live frames: a few per second)
            }
            EvaluationInfo = $"{report.Stats.Computed} computed, {report.Stats.Reused} reused in "
                             + $"{NodeViewModel.FormatDuration(report.Elapsed)} · Preview: {previewName}";

            // Tables are immutable and small: taken straight from the report, no copy, no background work.
            OutputRef? tableOutput = (SelectedNode ?? _outputNode).TableOutput;
            PreviewTable = TablePreviewViewModel.Update(PreviewTable,
                tableOutput is { } t ? report.GetTable(t.NodeId, t.PortId) : null);

            // Comparison windows BEFORE the preview below takes its image out of the report: they only borrow
            // (and copy) their images, and the same output may feed both.
            await UpdateComparisonsAsync(report, comparisons, generation);

            // The image is TAKEN out of the report: the report is disposed when this method ends, the preview
            // keeps the image (for pixel values) until the next one replaces it.
            Mat? image = imageSource is { } taken ? report.TakeFullResolution(taken) : null;
            // The mask is taken too: besides being drawn, it tells which region a Ctrl + click hits.
            Mat? overlay = overlaySource is { } maskSource ? report.TakeFullResolution(maskSource) : null;
            Bitmap? bitmap = null, overlayBitmap = null;
            try
            {
                // Converting a large photo (colour conversion + copy of ~50 MB for 12 Mpx) takes tens of
                // milliseconds: done on the thread pool, the UI thread stays free (slider drags stay smooth).
                // Reading the Mats there is safe: nobody else writes them, and they are disposed only on the
                // UI thread, when NEWER ones replace them.
                if (image is not null || overlay is not null)
                {
                    // The spare bitmap is handed over (taken out of the field): two refreshes running at once can
                    // never write into the same one.
                    WriteableBitmap? reuse = image is null ? null : _sparePreview;
                    if (reuse is not null)
                    {
                        _sparePreview = null;
                    }
                    (bitmap, overlayBitmap) = await Task.Run(() => CreatePreviewBitmaps(image, overlay, reuse));
                }
            }
            catch
            {
                image?.Dispose();
                overlay?.Dispose();
                throw;
            }

            // While we were converting, a newer refresh may have started (and may even finish first, e.g.
            // with a smaller image). Its result replaces ours; showing ours now would put an OLD image on top.
            if (generation != _refreshGeneration)
            {
                bitmap?.Dispose();
                overlayBitmap?.Dispose();
                image?.Dispose();
                overlay?.Dispose();
                return;
            }
            SetPreview(image, bitmap, previewType);
            PreviewOverlay = overlayBitmap; // OnPreviewOverlayChanged disposes the previous one
            Mat? previousMask = _overlayMask;
            _overlayMask = overlay;
            previousMask?.Dispose();
            // A live camera: the next frame only now that this one is ON SCREEN. Asked earlier, the next refresh
            // would start while this one still converts its bitmap - and replace it before it was ever shown.
            ScheduleLiveFrame(report);
        }
        catch (Exception ex)
        {
            StatusText = $"Error: {ex.Message}";
            AppLog.Error("Evaluation or preview update failed", ex);
        }
    }
}
