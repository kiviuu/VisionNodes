using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Nodify.Avalonia;
using VisionNodes.App.ViewModels.Editor;

namespace VisionNodes.App.Views;

/// <summary>The node canvas (see EditorView.axaml).</summary>
/// <remarks>
/// Code-behind is fine for pure VIEW glue: things that need a control and have no business logic.
/// Mouse handling for the context menu is exactly that.
/// </remarks>
public partial class EditorView : UserControl
{
    private Point? _rightPressPosition;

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

        // Drops of palette entries (the drag starts in MainWindow). DragOver decides what the mouse
        // cursor shows while hovering; Drop does the work.
        AddHandler(DragDrop.DragOverEvent, OnDragOver, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(DragDrop.DropEvent, OnDrop, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        // "Copy" cursor for node types, "not allowed" for anything else (e.g. files from Explorer).
        e.DragEffects = e.DataTransfer.TryGetValue(DragFormats.NodeType) is not null
            ? DragDropEffects.Copy
            : DragDropEffects.None;
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        if (DataContext is EditorViewModel editor && e.DataTransfer.TryGetValue(DragFormats.NodeType) is { } nodeType)
        {
            // GetLocationInsideEditor converts the mouse position into canvas coordinates (pan + zoom).
            editor.AddNodeAt(nodeType, Editor.GetLocationInsideEditor(e));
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
    private Rect? SelectedNodesBounds()
    {
        Rect? bounds = null;
        foreach (ItemContainer container in Editor.GetVisualDescendants().OfType<ItemContainer>())
        {
            if (container is { IsSelected: true, DataContext: NodeViewModel })
            {
                var rect = new Rect(container.Location, container.Bounds.Size);
                bounds = bounds is { } union ? union.Union(rect) : rect;
            }
        }
        return bounds;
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
