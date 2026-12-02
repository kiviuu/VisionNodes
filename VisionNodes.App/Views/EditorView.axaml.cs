using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Nodify.Avalonia;
using Nodify.Avalonia.Connections;
using VisionNodes.App.Controls;
using VisionNodes.App.ViewModels.Editor;

namespace VisionNodes.App.Views;

/// <summary>The node canvas (see EditorView.axaml).</summary>
/// <remarks>
/// Code-behind is fine for pure VIEW glue: things that need a control and have no business logic.
/// Mouse handling for the context menu is exactly that.
/// </remarks>
public partial class EditorView : UserControl
{
    // Screen DIPs per scroll unit when two fingers pan the canvas - the same as in the preview.
    private const double ScrollStep = 50;

    private readonly TouchpadScrollDetector _touchpad = new();

    // The editor ViewModel this view measures nodes for (see OnDataContextChanged).
    private EditorViewModel? _measuredEditor;

    private Point? _rightPressPosition;

    /// <summary>Runs once, before the first EditorView is created: settings for Nodify as a whole.</summary>
    static EditorView()
    {
        // While a wire is dragged, Nodify puts numbered badges (1-9) on the connectors that could take it;
        // pressing that digit connects. Switched off: it cluttered the canvas, and our own halo / grey-out
        // already shows where the wire fits. It is a STATIC (global) property of PendingConnection, not one
        // per wire - which is why it cannot be set in the wire's XAML.
        PendingConnection.HotKeysDisplayMode = HotKeysDisplayMode.None;
    }

    // The frame whose context menu is open (the menu's Click handlers act on it).
    private FrameViewModel? _menuFrame;

    public EditorView()
    {
        InitializeComponent();

        // Why not simply rely on NodifyEditor.ContextMenu?
        // Avalonia opens a ContextMenu from the ContextRequested event, which Control raises in its base
        // OnPointerReleased. NodifyEditor overrides OnPointerReleased (right-button drag = panning, with
        // the mouse captured) and routes the event to its own input processor instead, so the standard
        // path never fires. Nodify's own samples therefore open their menus by hand - so do we.
        //
        // handledEventsToo: true - Nodify marks pointer events as handled; a normal handler would never
        // be called. With this flag we still get them, after Nodify has done its work.
        AddHandler(PointerPressedEvent, OnAnyPointerPressed, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, OnAnyPointerReleased, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(PointerMovedEvent, OnAnyPointerMoved, RoutingStrategies.Bubble, handledEventsToo: true);

        // Double-click on a frame: edit its title, comment and colour.
        AddHandler(DoubleTappedEvent, OnAnyDoubleTapped, RoutingStrategies.Bubble, handledEventsToo: true);

        // Touchpad on the canvas: two fingers pan, a pinch zooms - a mouse wheel keeps zooming as before.
        // RoutingStrategies.Tunnel: a tunnel handler on the editor runs BEFORE the editor's own wheel handling
        // (Nodify's OnPointerWheelChanged runs in the bubble phase), so it can take the touchpad events first.
        // Mouse-wheel events are left unhandled and reach Nodify unchanged.
        Editor.AddHandler(PointerWheelChangedEvent, OnCanvasWheel, RoutingStrategies.Tunnel);
        Editor.AddHandler(PointerTouchPadGestureMagnifyEvent, OnCanvasMagnify); // pinch on a macOS trackpad

        // Drops of palette entries (the drag starts in MainWindow) and of files / folders from the system
        // (Explorer, Finder). DragOver decides what the mouse cursor shows while hovering; Drop does the work.
        AddHandler(DragDrop.DragOverEvent, OnDragOver, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(DragDrop.DropEvent, OnDrop, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    /// <summary>
    /// Wheel events on the canvas, before Nodify sees them. Nodify zooms on every wheel event; that is right
    /// for a mouse, but on a touchpad two fingers should move the canvas like a page, and only a pinch zoom.
    /// </summary>
    private void OnCanvasWheel(object? sender, PointerWheelEventArgs e)
    {
        if (TouchpadScrollDetector.IsZoomGesture(e))
        {
            // Ctrl + wheel, which is also what a Windows touchpad pinch sends. Nodify's own wheel zoom only
            // reacts WITHOUT a modifier key, so the zoom is done here - with Nodify's step (x 2^(1/3) per
            // wheel notch) and around the pointer, like its own.
            Editor.ZoomAtPosition(Math.Pow(2, e.Delta.Y / 3), Editor.GetLocationInsideEditor(e));
            e.Handled = true;
        }
        else if (_touchpad.IsTouchpadScroll(e))
        {
            // Two fingers: pan. UpdatePanning takes GRAPH units, so the screen step is divided by the zoom -
            // then the canvas follows the fingers equally fast at any zoom level.
            Editor.UpdatePanning(new Vector(e.Delta.X, e.Delta.Y) * (ScrollStep / Editor.ViewportZoom));
            e.Handled = true;
        }
        // Otherwise a mouse wheel: not handled here, Nodify zooms as before.
    }

    /// <summary>Pinch on a macOS trackpad: Delta is the change of scale (0.1 = 10 % bigger).</summary>
    private void OnCanvasMagnify(object? sender, PointerDeltaEventArgs e)
    {
        double magnification = e.Delta.X != 0 ? e.Delta.X : e.Delta.Y;
        Editor.ZoomAtPosition(1 + magnification, Editor.GetLocationInsideEditor(e));
        e.Handled = true;
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        // "Copy" cursor for node types and for files, "not allowed" for anything else (e.g. dragged text).
        // Contains only asks WHICH formats are offered - the files themselves are read on the drop.
        // (Which of the files are images is decided then too: here the list may not be readable yet.)
        e.DragEffects = e.DataTransfer.Contains(DragFormats.NodeType) || e.DataTransfer.Contains(DataFormat.File)
            ? DragDropEffects.Copy
            : DragDropEffects.None;
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        if (DataContext is not EditorViewModel editor)
        {
            return;
        }
        // GetLocationInsideEditor converts the mouse position into canvas coordinates (pan + zoom).
        Point location = Editor.GetLocationInsideEditor(e);

        if (e.DataTransfer.TryGetValue(DragFormats.NodeType) is { } nodeType)
        {
            editor.AddNodeAt(nodeType, location);
            e.Handled = true;
        }
        else if (e.DataTransfer.TryGetFiles() is { Length: > 0 } items)
        {
            // IStorageItem is Avalonia's cross-platform file: it may come from a sandbox or a phone and have no
            // path at all. Load image needs a real path, so only items with one are taken.
            List<string> paths = items.Select(item => item.TryGetLocalPath()).OfType<string>().ToList();
            // Dropped onto a node? Then that node may take the file (see DropFiles).
            editor.DropFiles(paths, location, ItemAt(e.GetPosition(Editor)) as NodeViewModel);
            e.Handled = true;
        }
    }

    private void OnAnyPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _rightPressPosition = e.GetCurrentPoint(this).Properties.IsRightButtonPressed ? e.GetPosition(this) : null;
    }

    private void OnAnyPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton != MouseButton.Right || _rightPressPosition is not { } pressedAt)
        {
            return;
        }
        _rightPressPosition = null;

        // Right DRAG pans the canvas; only a right CLICK (the mouse barely moved) opens the menu.
        // Same threshold Nodify uses to tell the two apart.
        // (In Avalonia "Point - Point" is again a Point, not a vector, so the length is computed here.)
        Point delta = e.GetPosition(this) - pressedAt;
        if (Math.Sqrt(delta.X * delta.X + delta.Y * delta.Y) > NodifyEditor.MouseActionSuppressionThreshold)
        {
            return;
        }

        if (DataContext is not EditorViewModel editor)
        {
            return;
        }

        // Node, frame or empty canvas? While panning, Nodify captures the mouse, so e.Source is the editor
        // itself; hit-testing the point tells what is really under the cursor. A node inside a frame is
        // found first: it is drawn on top (higher ZIndex), so the hit test reaches it before the frame.
        switch (ItemAt(e.GetPosition(Editor)))
        {
            case NodeViewModel node:
                // On a node: Copy / Cut / Duplicate / Delete for the selection (which now includes the node).
                editor.PrepareContextMenu(node);
                if (Resources["NodeContextMenu"] is ContextMenu nodeMenu)
                {
                    nodeMenu.DataContext = editor; // a resource inherits no DataContext (see the XAML)
                    nodeMenu.Open(Editor);
                    e.Handled = true;
                }
                return;

            case FrameViewModel frame:
                _menuFrame = frame;
                editor.PrepareContextMenu(frame); // Copy / Cut / Duplicate act on the selection
                if (Resources["FrameContextMenu"] is ContextMenu frameMenu)
                {
                    frameMenu.DataContext = editor;
                    frameMenu.Open(Editor);
                    e.Handled = true;
                }
                return;
        }

        if (Editor.ContextMenu is { } canvasMenu)
        {
            // "Editor" is a field generated by Avalonia from x:Name="Editor" in the XAML.
            // MouseLocation is already in canvas coordinates: pan and zoom are taken into account.
            editor.MenuLocation = Editor.MouseLocation;
            editor.SelectionBounds = SelectedNodesBounds();
            canvasMenu.Open(Editor);
            e.Handled = true;
        }
    }

    /// <summary>The node or frame under a point of the editor, or null for empty canvas.</summary>
    private CanvasItemViewModel? ItemAt(Point point) =>
        (Editor.InputHitTest(point) as Visual)?.FindAncestorOfType<ItemContainer>(includeSelf: true)?.DataContext
            as CanvasItemViewModel;

    /// <summary>
    /// The canvas rectangle covering every selected node, as Nodify drew them. Only the view knows the
    /// size of a node (it depends on its thumbnail, title, ports...), so the view measures it for
    /// "Add frame". ItemContainer.Location and Bounds are in canvas units: zoom and pan are a transform
    /// applied on top, so they do not matter here.
    /// </summary>
    private Rect? SelectedNodesBounds() =>
        NodesBounds(container => container is { IsSelected: true, DataContext: NodeViewModel });

    /// <summary>
    /// Where each of the given nodes is drawn and how big - what EditorViewModel.MeasureNodes asks for
    /// (templates). Nodes without a container yet (not drawn) are left out.
    /// </summary>
    private IReadOnlyDictionary<NodeViewModel, Rect> NodeRects(IReadOnlyCollection<NodeViewModel> nodes)
    {
        var wanted = nodes as ISet<NodeViewModel> ?? nodes.ToHashSet(); // fast lookups for many nodes
        var rects = new Dictionary<NodeViewModel, Rect>();
        foreach (ItemContainer container in Editor.GetVisualDescendants().OfType<ItemContainer>())
        {
            if (container.DataContext is NodeViewModel node && wanted.Contains(node))
            {
                rects[node] = new Rect(container.Location, container.Bounds.Size);
            }
        }
        return rects;
    }

    /// <summary>The union of the drawn rectangles of every node container that <paramref name="include"/> accepts.</summary>
    private Rect? NodesBounds(Func<ItemContainer, bool> include)
    {
        Rect? bounds = null;
        foreach (ItemContainer container in Editor.GetVisualDescendants().OfType<ItemContainer>())
        {
            if (include(container))
            {
                var rect = new Rect(container.Location, container.Bounds.Size);
                bounds = bounds is { } union ? union.Union(rect) : rect;
            }
        }
        return bounds;
    }

    /// <summary>
    /// A new DataContext (the editor ViewModel): give it the way to measure nodes. A ViewModel cannot look into
    /// the view, so the view hands it a function - and takes it back from a ViewModel it no longer shows.
    /// </summary>
    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_measuredEditor is not null)
        {
            _measuredEditor.MeasureNodes = null;
        }
        _measuredEditor = DataContext as EditorViewModel;
        if (_measuredEditor is not null)
        {
            _measuredEditor.MeasureNodes = NodeRects;
        }
    }

    private void OnAnyDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (ItemAt(e.GetPosition(Editor)) is FrameViewModel frame)
        {
            e.Handled = true;
            _ = EditFrameAsync(frame); // an event handler cannot await; EditFrameAsync handles its own errors
        }
    }

    private void OnEditFrameClick(object? sender, RoutedEventArgs e)
    {
        if (_menuFrame is { } frame)
        {
            _ = EditFrameAsync(frame);
        }
    }

    private void OnDeleteFrameClick(object? sender, RoutedEventArgs e)
    {
        if (_menuFrame is { } frame && DataContext is EditorViewModel editor)
        {
            editor.DeleteFrameCommand.Execute(frame);
        }
    }

    /// <summary>
    /// Opens the frame dialog. A dialog needs an owner WINDOW; TopLevel.GetTopLevel walks up from this
    /// control to the window that contains it. The change itself goes through the ViewModel (undo, dirty flag).
    /// </summary>
    private async Task EditFrameAsync(FrameViewModel frame)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner || DataContext is not EditorViewModel editor)
        {
            return;
        }
        try
        {
            var dialog = new FrameEditDialog(frame.Title, frame.Text, frame.Color);
            if (await dialog.ShowDialog<FrameEdit?>(owner) is { } edit)
            {
                editor.EditFrame(frame, edit.Title, edit.Text, edit.Color);
            }
        }
        catch (InvalidOperationException ex)
        {
            // ShowDialog refuses when the owner is closing or hidden; nothing was changed then.
            editor.StatusText = $"Cannot edit the frame: {ex.Message}";
        }
    }

    /// <summary>Remembers where the mouse is on the canvas, so Ctrl+V pastes under the cursor.</summary>
    private void OnAnyPointerMoved(object? sender, PointerEventArgs e)
    {
        if (DataContext is EditorViewModel editor)
        {
            editor.PointerLocation = Editor.MouseLocation;
        }
    }
}
