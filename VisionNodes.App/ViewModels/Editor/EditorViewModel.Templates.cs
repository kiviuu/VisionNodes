using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Input;
using Avalonia;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using VisionNodes.App.Services;
using VisionNodes.Core.Serialization;
using VisionNodes.Core.Templates;

namespace VisionNodes.App.ViewModels.Editor;

// Templates: reusable pieces of pipeline. Built-in ones come from Core (BuiltInTemplates), the user's own from
// UserTemplateStore (a folder of their own). Another "partial" part of the editor, like .Clipboard.cs.
public partial class EditorViewModel
{
    // Space between a frame's edges and the nodes inside, and the height of its title bar - used by "Add frame"
    // and by inserted templates, so both frames look the same.
    private const double FramePadding = 40, FrameHeader = 32;

    // The space one node is assumed to take when a template does not know its real size.
    private const double EstimatedNodeWidth = 230, EstimatedNodeHeight = 300;

    private readonly UserTemplateStore _userTemplates;
    private readonly ITemplateDialogService _templateDialogs;
    private readonly IReadOnlyList<PipelineTemplate> _builtInTemplates;
    private IReadOnlyList<PipelineTemplate> _ownTemplates = [];
    private IReadOnlyList<MenuItemViewModel> _templateMenu = [];

    /// <summary>The user's own templates, sorted by name (as last read from their folder).</summary>
    public IReadOnlyList<PipelineTemplate> OwnTemplates => _ownTemplates;

    /// <summary>Main menu Templates > Insert: the built-in templates, a separator, the user's own.</summary>
    public IReadOnlyList<MenuItemViewModel> TemplateMenu
    {
        get => _templateMenu;
        private set => SetProperty(ref _templateMenu, value);
    }

    /// <summary>
    /// Set by the view: where each of the given nodes is drawn and how big (canvas units). Only the view knows
    /// how big a node is - it depends on its thumbnail, title, ports and messages - so the ViewModel asks it.
    /// Nodes the view has not drawn yet are missing from the result.
    /// </summary>
    /// <remarks>
    /// A delegate the view fills in, instead of a reference to the view: the ViewModel still knows nothing
    /// about controls, and without a view (tests, a CLI one day) it is simply null - templates then estimate.
    /// </remarks>
    public Func<IReadOnlyCollection<NodeViewModel>, IReadOnlyDictionary<NodeViewModel, Rect>>? MeasureNodes { get; set; }

    /// <summary>How many nodes "save as template" would take now (the selection, nodes in selected frames).</summary>
    public int TemplateSelectionCount => CopySet().Nodes.Count;

    /// <summary>Reads the user's templates again and rebuilds every menu that lists templates.</summary>
    public void ReloadTemplates()
    {
        var warnings = new List<string>();
        _ownTemplates = _userTemplates.LoadAll(warnings);
        TemplateMenu = BuildTemplateItems(InsertTemplateCommand);
        CanvasMenu = BuildCanvasMenu(_registry);
        if (warnings.Count > 0)
        {
            StatusText = $"Some templates could not be read: {string.Join("; ", warnings)}";
        }
    }

    /// <summary>One entry per template; <paramref name="insert"/> decides where it lands.</summary>
    private IReadOnlyList<MenuItemViewModel> BuildTemplateItems(ICommand insert)
    {
        var items = _builtInTemplates.Select(t => Item(t)).ToList();
        items.Add(new MenuItemViewModel("-"));
        if (_ownTemplates.Count == 0)
        {
            items.Add(new MenuItemViewModel("(no own templates yet)", isEnabled: false,
                toolTip: "Select nodes, then Templates > Save selection as template."));
        }
        items.AddRange(_ownTemplates.Select(t => Item(t)));
        return items;

        MenuItemViewModel Item(PipelineTemplate template) => new(template.Name, command: insert, commandParameter: template,
            toolTip: $"{template.Description} ({template.NodeCount} nodes)".Trim());
    }

    // ---- inserting ----

    /// <summary>Templates > Insert: near the top-left of the visible canvas.</summary>
    [RelayCommand]
    private void InsertTemplate(PipelineTemplate template) => InsertTemplateAt(template, ViewportLocation + new Point(60, 60));

    /// <summary>Canvas right-click > Insert template: where the menu was opened.</summary>
    [RelayCommand]
    private void InsertTemplateAtMenuLocation(PipelineTemplate template) => InsertTemplateAt(template, MenuLocation);

    /// <summary>
    /// Inserts a template INTO the project - nothing else is replaced - inside a new orange frame named after it.
    /// One undo step, recorded in two parts (see <see cref="FinishTemplateInsert"/>).
    /// </summary>
    private void InsertTemplateAt(PipelineTemplate template, Point corner)
    {
        // Like Edit(), but the history entry is committed only at the END of the second step, so the insertion
        // and the later layout fix are ONE undo step.
        _history.FlushPending();
        try
        {
            // The same path as Paste: fresh ids, the normal loader with all its checks, wires re-created.
            // The nodes start Padding (+ the title bar) inside the frame.
            string fragment = JsonSerializer.Serialize(template.Graph, GraphJsonOptions.Instance);
            PasteFragment(fragment, new Point(corner.X + FramePadding, corner.Y + FramePadding + FrameHeader));
        }
        catch (InvalidDataException ex)
        {
            // A user template from a newer version may contain node types this one does not know.
            // FromDocument throws before anything was added, so there is nothing to undo.
            StatusText = $"Cannot insert '{template.Name}': {ex.Message}";
            return;
        }
        List<NodeViewModel> inserted = SelectedNodes.ToList(); // PasteFragment selected exactly the new nodes

        // A first guess of the frame (the size saved with the template, or an estimate); fixed in step two.
        (double width, double height) = TemplateSize(template);
        var frame = new FrameViewModel(Guid.NewGuid(), FrameResizedCommand)
        {
            Title = template.Name,
            Color = FrameColor.Orange, // stands out: "this block came from a template"
            Location = corner,
            Size = new Size(width + 2 * FramePadding, height + 2 * FramePadding + FrameHeader) // title bar included
        };
        CanvasItems.Insert(CanvasItems.TakeWhile(item => item is FrameViewModel).Count(), frame); // under the nodes
        SelectedItems.Add(frame); // with the pasted nodes: everything can be moved as one group
        StatusText = $"Inserted '{template.Name}' ({template.NodeCount} nodes) - connect its first input to an image.";

        // Step two needs the REAL size of every new node, and only the view knows it - after it has created and
        // measured them in its next layout pass. DispatcherPriority.Loaded runs right after layout (and before
        // any further user input), the same trick as when the palette widens itself.
        Dispatcher.UIThread.Post(() => FinishTemplateInsert(frame, inserted, $"Insert {template.Name}", attempt: 1),
            DispatcherPriority.Loaded);
    }

    /// <summary>
    /// Step two of inserting a template, once the nodes are drawn: spread them so none overlaps (wires stay
    /// visible), fit the frame around them, move the whole block to free space - then record the undo step.
    /// </summary>
    private void FinishTemplateInsert(FrameViewModel frame, IReadOnlyList<NodeViewModel> nodes, string description, int attempt)
    {
        IReadOnlyDictionary<NodeViewModel, Rect>? measured = MeasureNodes?.Invoke(nodes);
        bool ready = measured is not null && nodes.All(n => measured.TryGetValue(n, out Rect r) && r.Width > 0 && r.Height > 0);
        if (!ready && measured is not null && attempt < 3)
        {
            // Not laid out yet (a heavily loaded UI thread): try again after the next layout pass.
            Dispatcher.UIThread.Post(() => FinishTemplateInsert(frame, nodes, description, attempt + 1), DispatcherPriority.Loaded);
            return;
        }
        try
        {
            if (ready)
            {
                // Room for the thumbnail a node will show once an image arrives: without it the nodes would grow
                // out of the frame (and into each other) the moment the template is connected.
                Dictionary<NodeViewModel, Size> sizes = nodes.ToDictionary(n => n, n => measured![n].Size is var s
                    && n.PreviewOutput is not null && n.Thumbnail is null
                    ? new Size(s.Width, s.Height + ThumbnailAllowance)
                    : s);
                SpreadOut(nodes, sizes);
                FitFrame(frame, nodes, sizes);
                if (MoveToFreeSpace(frame, nodes))
                {
                    // It landed further down: show it.
                    ViewportLocation = new Point(frame.Location.X - 40, frame.Location.Y - 40);
                    StatusText += " (Placed below the existing nodes.)";
                }
            }
        }
        finally
        {
            _history.Commit(description); // the insertion and the layout fix: one undo step
        }
    }

    // Space between columns (room for the wires to be seen) and between nodes stacked in one column.
    private const double ColumnGap = 60, RowGap = 30;

    // A thumbnail is at most 160 px (EvaluationSession), plus a little margin around it.
    private const double ThumbnailAllowance = 170;

    // Space kept free around an inserted template's frame.
    private const double FrameGap = 40;

    /// <summary>
    /// Pushes the template's nodes apart where they would overlap, keeping its arrangement: columns (nodes with
    /// the same X) stay left to right and aligned, nodes in a column stay top to bottom. Nothing moves that
    /// does not have to - a user's own careful layout stays as it was.
    /// </summary>
    private static void SpreadOut(IReadOnlyList<NodeViewModel> nodes, IReadOnlyDictionary<NodeViewModel, Size> sizes)
    {
        var placed = new List<Rect>();
        double shift = 0; // how far the columns so far were pushed right: later columns move along
        foreach (IGrouping<double, NodeViewModel> column in nodes.GroupBy(n => n.Location.X).OrderBy(g => g.Key))
        {
            // Inside the column: each node at least RowGap below the one above it.
            var tops = new Dictionary<NodeViewModel, double>();
            double? previousBottom = null;
            foreach (NodeViewModel node in column.OrderBy(n => n.Location.Y))
            {
                double top = previousBottom is { } bottom ? Math.Max(node.Location.Y, bottom + RowGap) : node.Location.Y;
                tops[node] = top;
                previousBottom = top + sizes[node].Height;
            }

            // The whole column: right of every earlier node it would overlap vertically.
            double x = column.Key + shift;
            foreach (NodeViewModel node in column)
            {
                double top = tops[node], bottom = top + sizes[node].Height;
                foreach (Rect other in placed.Where(p => top < p.Bottom + RowGap && p.Top < bottom + RowGap))
                {
                    x = Math.Max(x, other.Right + ColumnGap);
                }
            }
            shift = x - column.Key;

            foreach (NodeViewModel node in column)
            {
                node.Location = new Point(x, tops[node]);
                placed.Add(new Rect(node.Location, sizes[node]));
            }
        }
    }

    /// <summary>The frame exactly around the nodes, with the same margins as "Add frame".</summary>
    private static void FitFrame(FrameViewModel frame, IReadOnlyList<NodeViewModel> nodes, IReadOnlyDictionary<NodeViewModel, Size> sizes)
    {
        Rect area = nodes.Select(n => new Rect(n.Location, sizes[n])).Aggregate((a, b) => a.Union(b));
        frame.Location = new Point(area.X - FramePadding, area.Y - FramePadding - FrameHeader);
        frame.Size = new Size(area.Width + 2 * FramePadding, area.Height + 2 * FramePadding + FrameHeader);
    }

    /// <summary>
    /// If the frame lies on other nodes or frames, moves it (with its nodes) down until it is free. Needed
    /// because a frame takes along whatever lies inside it when it is dragged - also nodes that are not its own.
    /// Returns true when it had to move.
    /// </summary>
    private bool MoveToFreeSpace(FrameViewModel frame, IReadOnlyList<NodeViewModel> nodes)
    {
        List<NodeViewModel> others = Nodes.Except(nodes).ToList();
        List<Rect> obstacles = (MeasureNodes?.Invoke(others).Values ?? Enumerable.Empty<Rect>())
            .Concat(Frames.Where(f => f != frame).Select(f => new Rect(f.Location, f.Size)))
            .ToList();

        var area = new Rect(frame.Location, frame.Size);
        double offset = 0;
        // Each step jumps below the lowest obstacle in the way, so this ends after at most one step per obstacle.
        for (int step = 0; step <= obstacles.Count; step++)
        {
            Rect candidate = area.Translate(new Vector(0, offset)).Inflate(FrameGap);
            List<Rect> hits = obstacles.Where(o => o.Intersects(candidate)).ToList();
            if (hits.Count == 0)
            {
                break;
            }
            offset = hits.Max(o => o.Bottom) + FrameGap - area.Y;
        }
        if (offset <= 0)
        {
            return false;
        }
        frame.Location = new Point(frame.Location.X, frame.Location.Y + offset);
        foreach (NodeViewModel node in nodes)
        {
            node.Location = new Point(node.Location.X, node.Location.Y + offset);
        }
        return true;
    }

    /// <summary>The space the template's nodes take: as measured when it was saved, or estimated.</summary>
    private static (double Width, double Height) TemplateSize(PipelineTemplate template)
    {
        if (template.Width > 0 && template.Height > 0)
        {
            return (template.Width, template.Height);
        }
        List<NodeDocument> nodes = template.Graph.Nodes;
        return nodes.Count == 0
            ? (0, 0)
            : (nodes.Max(n => n.X) + EstimatedNodeWidth, nodes.Max(n => n.Y) + EstimatedNodeHeight);
    }

    // ---- saving ----

    private bool CanSaveTemplate() => TemplateSelectionCount > 0;

    /// <summary>Templates menu / node or frame menu: asks for a name and saves the selection as a template.</summary>
    [RelayCommand(CanExecute = nameof(CanSaveTemplate))]
    private async Task SaveSelectionAsTemplateAsync()
    {
        (List<NodeViewModel> nodes, List<FrameViewModel> frames) = CopySet();
        if (nodes.Count == 0)
        {
            return;
        }
        // Saving one frame (right-click on it)? Its title is the natural name.
        string suggested = frames.Count == 1 && !string.IsNullOrWhiteSpace(frames[0].Title) ? frames[0].Title : "My template";
        TemplateDetails? details = await _templateDialogs.AskDetailsAsync("Save as template", suggested, "",
            _ownTemplates.Select(t => t.Name).ToList(), allowReplace: true);
        if (details is not null)
        {
            SaveTemplateFromSelection(details.Name, details.Description);
        }
    }

    /// <summary>
    /// Saves the current selection as the user template <paramref name="name"/> - a new one, or replacing the
    /// one of that name. Returns false (and says why in the status bar) when it could not be saved.
    /// </summary>
    public bool SaveTemplateFromSelection(string name, string description)
    {
        List<NodeViewModel> nodes = CopySet().Nodes;
        try
        {
            // The real size on the canvas: the first guess of an inserted copy's frame.
            IReadOnlyDictionary<NodeViewModel, Rect>? rects = MeasureNodes?.Invoke(nodes);
            Rect? bounds = rects is { Count: > 0 } ? rects.Values.Aggregate((a, b) => a.Union(b)) : null;
            PipelineTemplate template = TemplateFactory.Create(name, description, CaptureLevelDocument(),
                nodes.Select(n => n.Node.Id).ToHashSet(), _registry, bounds?.Width ?? 0, bounds?.Height ?? 0);
            bool replaced = _userTemplates.Exists(template.Name);
            _userTemplates.Save(template);
            ReloadTemplates();
            StatusText = $"{(replaced ? "Replaced" : "Saved")} template '{template.Name}': {template.NodeCount} node(s), "
                         + "parameters and wires (file paths are not stored).";
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            StatusText = $"Cannot save the template: {ex.Message}";
            AppLog.Warning("Save template failed", ex);
            return false;
        }
    }

    /// <summary>Templates > Manage my templates.</summary>
    [RelayCommand]
    private Task ManageTemplatesAsync() =>
        _templateDialogs.ShowManagerAsync(new TemplateManagerViewModel(this, _templateDialogs, _userTemplates));
}
