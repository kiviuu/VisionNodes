using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Nodify.Avalonia;
using Nodify.Avalonia.Connections;
using VisionNodes.App.Controls;
using VisionNodes.App.ViewModels;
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

        // A minimap item that moves must re-lay out the minimap. Nodify invalidates the item's Parent, which in
        // Avalonia is the logical parent (the Minimap itself), not the MinimapPanel that places the items - the
        // panel keeps its valid measure and the item stays where it was until the whole list is rebuilt (undo,
        // open). The visual parent is the panel.
        MinimapItem.LocationProperty.Changed.AddClassHandler<MinimapItem>(
            (item, _) => (item.GetVisualParent() as Layoutable)?.InvalidateMeasure());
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

        // Double-click on a group: open it. NOT through DoubleTapped: Avalonia raises that only when both clicks
        // hit the SAME element, and the first click on a node makes Nodify select it and capture the mouse -
        // so the second click often reports another source and the double tap never comes. The press itself
        // knows its ClickCount (time + distance, counted by the mouse device), whatever element it hits.
        // Tunnel: we see it before Nodify, which would otherwise start dragging the node.
        Editor.AddHandler(PointerPressedEvent, OnCanvasPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);

        // Touchpad on the canvas: two fingers pan, a pinch zooms - a mouse wheel zooms (Nodify).
        // RoutingStrategies.Tunnel: a tunnel handler on the editor runs BEFORE the editor's own wheel handling
        // (Nodify's OnPointerWheelChanged runs in the bubble phase), so it can take the touchpad events first.
        // Mouse-wheel events are left unhandled and reach Nodify unchanged.
        Editor.AddHandler(PointerWheelChangedEvent, OnCanvasWheel, RoutingStrategies.Tunnel);
        Editor.AddHandler(PointerTouchPadGestureMagnifyEvent, OnCanvasMagnify); // pinch on a macOS trackpad

        // Drops of palette entries (the drag starts in MainWindow) and of files / folders from the system
        // (Explorer, Finder). DragOver decides what the mouse cursor shows while hovering; Drop does the work.
        AddHandler(DragDrop.DragOverEvent, OnDragOver, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(DragDrop.DropEvent, OnDrop, RoutingStrategies.Bubble, handledEventsToo: true);

        // Space / Tab on the canvas opens quick add. Tunnel again: Nodify and Avalonia's Tab navigation
        // (focus to the next control) must not get the key first.
        Editor.AddHandler(KeyDownEvent, OnCanvasKeyDown, RoutingStrategies.Tunnel);

        // Inside the search box: the arrows move the highlight in the list, Enter adds, Escape closes. Tunnel
        // on the TextBox itself = before the TextBox's own key handling (which would move the caret instead).
        QuickAddSearch.AddHandler(KeyDownEvent, OnQuickAddKeyDown, RoutingStrategies.Tunnel);
        QuickAddList.AddHandler(KeyDownEvent, OnQuickAddKeyDown, RoutingStrategies.Tunnel);
        Editor.SizeChanged += OnEditorSizeChanged;
    }

    // The search box's tallest size when the canvas has room for it (see EditorView.axaml).
    private const double QuickAddMaxHeight = 460;

    /// <summary>
    /// A small canvas (small window, big preview): the search box may not be taller than the canvas, otherwise
    /// it could not fit inside it. 16 = the margin PopupInsideConverter keeps on both sides; 200 = still usable.
    /// </summary>
    private void OnEditorSizeChanged(object? sender, SizeChangedEventArgs e) =>
        QuickAddBox.MaxHeight = Math.Max(200, Math.Min(QuickAddMaxHeight, e.NewSize.Height - 16));

    /// <summary>
    /// True for events that really come from the canvas. A Popup's content lives in its own layer, but its
    /// events still BUBBLE up to the control that holds the Popup (this view) - a right click in the search
    /// box must not open the canvas menu, a double click there must not edit the frame under it.
    /// </summary>
    private bool IsFromCanvas(RoutedEventArgs e) =>
        e.Source is Visual source && (source == Editor || Editor.IsVisualAncestorOf(source));

    /// <summary>Space or Tab (no modifier) on the canvas: open the node search at the mouse.</summary>
    private void OnCanvasKeyDown(object? sender, KeyEventArgs e)
    {
        // F2 on a selected group or Python node: rename it (the usual "rename" key on Windows and in most editors).
        if (e is { Key: Key.F2, KeyModifiers: KeyModifiers.None } && e.Source is not TextBox
            && DataContext is EditorViewModel { SelectedNode: { CanRename: true } selected })
        {
            e.Handled = true;
            _ = RenameNodeAsync(selected);
            return;
        }

        if (e.Key is not (Key.Space or Key.Tab) || e.KeyModifiers != KeyModifiers.None
            || DataContext is not EditorViewModel editor)
        {
            return;
        }
        // The key belongs to a button or text field inside a node (Space presses a focused button).
        if (e.Source is TextBox or Button)
        {
            return;
        }
        // Mouse over the canvas: open the box there. Otherwise (keyboard user, mouse elsewhere) in the upper
        // middle of the visible part. Bounds are view units; divided by the zoom they become canvas units.
        Point location = Editor.IsPointerOver
            ? editor.PointerLocation
            : Editor.ViewportLocation + new Vector(Editor.Bounds.Width / 2, Editor.Bounds.Height / 3) / Editor.ViewportZoom;
        editor.OpenQuickAdd(location);
        e.Handled = true;
    }

    /// <summary>
    /// The popup is open: put the keyboard focus into its search field. Posted, not done right away: the
    /// popup's content is attached and laid out only after Opened, and an element that is not yet in the
    /// visual tree cannot take focus.
    /// </summary>
    private void OnQuickAddOpened(object? sender, EventArgs e) =>
        Dispatcher.UIThread.Post(() => QuickAddSearch.Focus(), DispatcherPriority.Loaded);

    /// <summary>Back to the canvas, so the next Space / Delete / Ctrl+V reaches it again.</summary>
    private void OnQuickAddClosed(object? sender, EventArgs e) => Editor.Focus();

    private void OnQuickAddKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not EditorViewModel { QuickAdd: var quickAdd })
        {
            return;
        }
        switch (e.Key)
        {
            case Key.Down:
                quickAdd.MoveSelection(1);
                break;
            case Key.Up:
                quickAdd.MoveSelection(-1);
                break;
            case Key.PageDown:
                quickAdd.MoveSelection(8);
                break;
            case Key.PageUp:
                quickAdd.MoveSelection(-8);
                break;
            // Tab / Shift+Tab move through the list too (instead of moving the focus out of the box).
            case Key.Tab:
                quickAdd.MoveSelection(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1);
                break;
            case Key.Enter:
                quickAdd.ConfirmCommand.Execute(null);
                break;
            case Key.Escape:
                quickAdd.Close();
                break;
            default:
                return; // a letter: the TextBox types it
        }
        e.Handled = true;
    }

    /// <summary>A click on a row adds that node (a click selects it first, so Tapped finds it selected).</summary>
    private void OnQuickAddListTapped(object? sender, TappedEventArgs e)
    {
        if ((e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is PaletteItemViewModel item
            && DataContext is EditorViewModel editor)
        {
            editor.QuickAdd.ConfirmCommand.Execute(item);
        }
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
        // Otherwise a mouse wheel: not handled here, Nodify zooms.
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
        e.DragEffects = e.DataTransfer.Contains(DragFormats.PaletteItem) || e.DataTransfer.Contains(DataFormat.File)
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

        if (e.DataTransfer.TryGetValue(DragFormats.PaletteItem) is { } paletteItem)
        {
            editor.AddNodeAt(paletteItem, location);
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
        if (!IsFromCanvas(e))
        {
            return;
        }
        _rightPressPosition = e.GetCurrentPoint(this).Properties.IsRightButtonPressed ? e.GetPosition(this) : null;
    }

    private void OnAnyPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton != MouseButton.Right || _rightPressPosition is not { } pressedAt || !IsFromCanvas(e))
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
                editor.ContextPort = ConnectorAt(e.GetPosition(Editor)); // on a group's port: "Rename port..." 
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
                if (Resources[frame is CommentViewModel ? "CommentContextMenu" : "FrameContextMenu"] is ContextMenu frameMenu)
                {
                    frameMenu.DataContext = editor;
                    frameMenu.Open(Editor);
                    e.Handled = true;
                }
                return;
        }

        if (Editor.ContextMenu is { } canvasMenu)
        {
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
    // ---- keys Nodify believes are still held ----

    private Window? _window;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _window = TopLevel.GetTopLevel(this) as Window;
        if (_window is not null)
        {
            _window.Activated += OnWindowActivated;
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_window is not null)
        {
            _window.Activated -= OnWindowActivated;
            _window = null;
        }
        base.OnDetachedFromVisualTree(e);
    }

    /// <summary>
    /// The main window has the keyboard again (another window closed, or the user came back with Alt+Tab).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Nodify remembers which keys are held - per window, from the KeyDown / KeyUp events that window received
    /// (KeyboardState) - and ignores mouse gestures while an ordinary key is held (it could be part of a key + mouse
    /// gesture). Ctrl+Shift+E opens the Python window ON KEY DOWN; that window takes the focus, so the release of E
    /// goes to it, never to the main window. For Nodify, E then stays pressed for good: dragging nodes, wires and
    /// panning stop working, the wheel and menus do not (they are not gestures). A race - it depended on whether the
    /// key was released before the new window appeared. The same could happen after F1, Ctrl+B, or Alt+Tab.
    /// </para>
    /// <para>
    /// Fix: when the window is activated again, every key Nodify still counts as held gets the KeyUp it missed
    /// (raised on the editor; it bubbles up to the window, where Nodify listens). A key that IS still physically held
    /// comes back at once with the keyboard's auto-repeat.
    /// </para>
    /// </remarks>
    private void OnWindowActivated(object? sender, EventArgs e)
    {
        foreach (Key key in AllKeys.Where(key => Nodify.Avalonia.Helpers.Gestures.KeyboardState.IsKeyDown(key, Editor)))
        {
            Editor.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyUpEvent, Key = key, Source = Editor });
        }
        (DataContext as EditorViewModel)?.CheckFiles();
    }

    // Distinct: some keys have two names with the same value (e.g. Enter = Return).
    private static readonly Key[] AllKeys = Enum.GetValues<Key>().Where(k => k != Key.None).Distinct().ToArray();

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_measuredEditor is not null)
        {
            _measuredEditor.MeasureNodes = null;
            _measuredEditor.NewCommentRequested = null;
        }
        _measuredEditor = DataContext as EditorViewModel;
        if (_measuredEditor is not null)
        {
            _measuredEditor.MeasureNodes = NodeRects;
            _measuredEditor.NewCommentRequested = comment => _ = EditCommentAsync(comment, isNew: true);
        }
    }

    private void OnAnyDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (!IsFromCanvas(e))
        {
            return;
        }
        switch (ItemAt(e.GetPosition(Editor)))
        {
            case FrameViewModel frame:
                e.Handled = true;
                _ = EditFrameAsync(frame); // an event handler cannot await; EditFrameAsync handles its own errors
                break;
        }
    }

    /// <summary>
    /// The second press of a left double-click: on a group's port, rename it; elsewhere on a group, open the
    /// group (see the constructor for why it is detected here).
    /// </summary>
    private void OnCanvasPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.ClickCount != 2 || !e.GetCurrentPoint(Editor).Properties.IsLeftButtonPressed
            || e.Source is Button or TextBox || DataContext is not EditorViewModel editor)
        {
            return;
        }
        Point point = e.GetPosition(Editor);
        if (WireAt(point) is { } wire)
        {
            // A double-click on a wire: a reroute point there. MouseLocation = canvas coordinates (pan and zoom applied).
            e.Handled = true;
            Point at = Editor.MouseLocation;
            Dispatcher.UIThread.Post(() => editor.InsertReroute(wire, at));
        }
        else if (ConnectorAt(point) is { } port && EditorViewModel.CanRenamePort(port))
        {
            e.Handled = true;
            Dispatcher.UIThread.Post(() => _ = RenamePortAsync(port));
        }
        else if (ItemAt(point) is NodeViewModel { IsGroup: true } group)
        {
            e.Handled = true;
            // Posted: opening a group replaces everything on the canvas, which must not happen while Nodify is
            // still in the middle of handling this very press.
            Dispatcher.UIThread.Post(() => editor.OpenGroupCommand.Execute(group));
        }
        else if (ItemAt(point) is NodeViewModel { IsPython: true } python)
        {
            // A Python node: its code editor. Posted for the same reason - a modal window opened from inside the
            // press would leave Nodify's drag of the node half-done.
            e.Handled = true;
            Dispatcher.UIThread.Post(() => editor.EditPythonCodeCommand.Execute(python));
        }
        else if (ItemAt(point) is CommentViewModel comment)
        {
            // A comment is an ordinary canvas item, not a GroupingNode: like a node, the first click captures the
            // mouse, so DoubleTapped (frames) never comes. Its dialog, posted like the code editor above.
            e.Handled = true;
            Dispatcher.UIThread.Post(() => _ = EditFrameAsync(comment));
        }
    }

    /// <summary>
    /// The connector under a point, or null. Every element of a connector has the ConnectorViewModel as its
    /// DataContext (inherited from the NodeInput / NodeOutput), the rest of the node the NodeViewModel - so the
    /// first ConnectorViewModel on the way up from the hit element, before the node's container, is the one.
    /// </summary>
    private ConnectorViewModel? ConnectorAt(Point point) =>
        (Editor.InputHitTest(point) as Visual)?.GetSelfAndVisualAncestors()
            .TakeWhile(visual => visual is not ItemContainer)
            .OfType<Control>()
            .Select(control => control.DataContext)
            .OfType<ConnectorViewModel>()
            .FirstOrDefault();

    /// <summary>The wire under a point, or null - the same walk up the visual tree as ConnectorAt.</summary>
    private ConnectionViewModel? WireAt(Point point) =>
        (Editor.InputHitTest(point) as Visual)?.GetSelfAndVisualAncestors()
            .TakeWhile(visual => visual != Editor)
            .OfType<Control>()
            .Select(control => control.DataContext)
            .OfType<ConnectionViewModel>()
            .FirstOrDefault();

    /// <summary>The wheel over the minimap: zoom the canvas there (the minimap only reports where and how much).</summary>
    private void OnMinimapZoom(object? sender, Nodify.Avalonia.Events.ZoomEventArgs e)
    {
        Editor.ZoomAtPosition(e.Zoom, e.Location);
        e.Handled = true;
    }

    private void OnRenameNodeClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is EditorViewModel { SelectedNode: { CanRename: true } node })
        {
            _ = RenameNodeAsync(node);
        }
    }

    private void OnRenamePortClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is EditorViewModel { ContextPort: { } port })
        {
            _ = RenamePortAsync(port);
        }
    }

    private Task RenameNodeAsync(NodeViewModel node) => node.IsGroup
        ? AskNameAsync("Rename group", "Name of the group (its header, and the path above the canvas when it is open):",
            node.Title, (editor, name) => editor.RenameNode(node, name))
        : AskNameAsync("Rename node", "Name of the node (its header; empty: Python):",
            node.Title, (editor, name) => editor.RenameNode(node, name));

    private Task RenamePortAsync(ConnectorViewModel port) =>
        AskNameAsync("Rename port",
            "Name of this port of the group (shown on the group outside, and on its input / output point inside):",
            port.Title, (editor, name) => editor.RenameGroupPort(port, name));

    /// <summary>The rename dialog; the change itself goes through the ViewModel (undo, dirty flag).</summary>
    private async Task AskNameAsync(string title, string label, string current, Action<EditorViewModel, string> apply)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner || DataContext is not EditorViewModel editor)
        {
            return;
        }
        try
        {
            if (await new RenameDialog(title, label, current).ShowDialog<string?>(owner) is { } name)
            {
                apply(editor, name);
            }
        }
        catch (InvalidOperationException ex)
        {
            // ShowDialog refuses when the owner is closing or hidden; nothing was changed then.
            editor.StatusText = $"Cannot rename: {ex.Message}";
        }
    }

    private void OnEditFrameClick(object? sender, RoutedEventArgs e)
    {
        if (_menuFrame is { } frame)
        {
            _ = EditFrameAsync(frame); // a comment gets the comment dialog there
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
        if (frame is CommentViewModel comment)
        {
            await EditCommentAsync(comment, isNew: false);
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

    /// <summary>
    /// The comment dialog - for a new comment (canvas menu "Add comment...": OK adds it, Cancel adds nothing) or an
    /// existing one (double-click, its menu). The change goes through the ViewModel: one undo step.
    /// </summary>
    private async Task EditCommentAsync(CommentViewModel comment, bool isNew)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner || DataContext is not EditorViewModel editor)
        {
            return;
        }
        try
        {
            var dialog = new CommentEditDialog(comment.Kind, comment.Title, comment.Text, isNew);
            if (await dialog.ShowDialog<CommentEdit?>(owner) is { } edit)
            {
                if (isNew)
                {
                    editor.AddComment(comment, edit.Kind, edit.Title, edit.Text);
                }
                else
                {
                    editor.EditComment(comment, edit.Kind, edit.Title, edit.Text);
                }
            }
        }
        catch (InvalidOperationException ex)
        {
            editor.StatusText = $"Cannot edit the comment: {ex.Message}";
        }
    }

    /// <summary>Remembers where the mouse is on the canvas, so Ctrl+V pastes under the cursor.</summary>
    private void OnAnyPointerMoved(object? sender, PointerEventArgs e)
    {
        if (IsFromCanvas(e) && DataContext is EditorViewModel editor)
        {
            editor.PointerLocation = Editor.MouseLocation;
        }
    }
}
