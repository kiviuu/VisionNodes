using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Input;
using Avalonia;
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
    /// Set by the view: how much canvas the given nodes take (their bounding box). Only the view knows how big
    /// a node is drawn - it depends on its thumbnail, title and ports - so the ViewModel asks it.
    /// </summary>
    /// <remarks>
    /// A delegate the view fills in, instead of a reference to the view: the ViewModel still knows nothing
    /// about controls, and without a view (tests, a CLI one day) it is simply null - templates then estimate.
    /// </remarks>
    public Func<IReadOnlyCollection<NodeViewModel>, Rect?>? MeasureNodes { get; set; }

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
    /// Inserts a template INTO the project - nothing else is replaced - inside a new frame named after it, with
    /// the frame's top-left corner at <paramref name="corner"/>. One undo step.
    /// </summary>
    private void InsertTemplateAt(PipelineTemplate template, Point corner)
    {
        try
        {
            Edit($"Insert {template.Name}", () =>
            {
                // The same path as Paste: fresh ids, the normal loader with all its checks, wires re-created.
                // The nodes start Padding (+ the title bar) inside the frame.
                string fragment = JsonSerializer.Serialize(template.Graph, GraphJsonOptions.Instance);
                PasteFragment(fragment, new Point(corner.X + FramePadding, corner.Y + FramePadding + FrameHeader));

                (double width, double height) = TemplateSize(template);
                var frame = new FrameViewModel(Guid.NewGuid(), FrameResizedCommand)
                {
                    Title = template.Name,
                    Location = corner,
                    // The WHOLE frame, title bar included (see AddFrame).
                    Size = new Size(width + 2 * FramePadding, height + 2 * FramePadding + FrameHeader)
                };
                CanvasItems.Insert(CanvasItems.TakeWhile(item => item is FrameViewModel).Count(), frame); // under the nodes
                SelectedItems.Add(frame); // with the pasted nodes: everything can be moved as one group
            });
            StatusText = $"Inserted '{template.Name}' ({template.NodeCount} nodes) - connect its first input to an image.";
        }
        catch (InvalidDataException ex)
        {
            // A user template from a newer version may contain node types this one does not know.
            StatusText = $"Cannot insert '{template.Name}': {ex.Message}";
        }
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
            // The real size on the canvas: the frame of an inserted copy will fit it exactly.
            Rect? bounds = MeasureNodes?.Invoke(nodes);
            PipelineTemplate template = TemplateFactory.Create(name, description, CaptureDocument(projectDirectory: null),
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
            return false;
        }
    }

    /// <summary>Templates > Manage my templates.</summary>
    [RelayCommand]
    private Task ManageTemplatesAsync() =>
        _templateDialogs.ShowManagerAsync(new TemplateManagerViewModel(this, _templateDialogs, _userTemplates));
}
