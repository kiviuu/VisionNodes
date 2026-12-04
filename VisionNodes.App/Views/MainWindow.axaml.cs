using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using VisionNodes.App.Services;
using VisionNodes.App.ViewModels;
using VisionNodes.Core.Registry;

namespace VisionNodes.App.Views;

public partial class MainWindow : Window
{
    private bool _closeConfirmed;

    // Palette drag: the press is remembered, the drag starts only once the mouse has really moved.
    private PointerPressedEventArgs? _palettePress;
    private PaletteItemViewModel? _paletteDragItem;
    private Point _palettePressPosition;

    public MainWindow()
    {
        InitializeComponent();

        // handledEventsToo: TreeViewItem handles the press itself (to select the item), so a normal
        // handler would not be called.
        PaletteTree.AddHandler(PointerPressedEvent, OnPalettePointerPressed, RoutingStrategies.Bubble, handledEventsToo: true);
        PaletteTree.AddHandler(PointerMovedEvent, OnPalettePointerMoved, RoutingStrategies.Bubble, handledEventsToo: true);
        PaletteTree.AddHandler(PointerReleasedEvent, (_, _) => _palettePress = null, RoutingStrategies.Bubble, handledEventsToo: true);

        // Categories: open/close with a single click, and widen the palette if an opened one does not fit.
        PaletteTree.AddHandler(TappedEvent, OnPaletteTapped, RoutingStrategies.Bubble, handledEventsToo: true);
        PaletteTree.AddHandler(TreeViewItem.ExpandedEvent, OnPaletteCategoryExpanded, RoutingStrategies.Bubble);
    }

    /// <summary>A single click on a category header toggles it (TreeView's own gesture is a double-click).</summary>
    /// <remarks>
    /// Avalonia raises Tapped after the first click and DoubleTapped on the second press of a double-click
    /// (without a second Tapped). TreeViewItem toggles on DoubleTapped by itself, so a double-click now
    /// behaves exactly like two single clicks: open, then close. Predictable, no fighting.
    /// </remarks>
    private void OnPaletteTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is not Visual source)
        {
            return;
        }
        // The small arrow is a ToggleButton that already toggles the item on its own;
        // toggling here as well would undo it.
        if (source.FindAncestorOfType<ToggleButton>(includeSelf: true) is not null)
        {
            return;
        }
        // Nearest TreeViewItem: for a click inside a node entry this is the entry itself (DataContext =
        // PaletteItemViewModel), so only clicks on a category header get here.
        if (source.FindAncestorOfType<TreeViewItem>(includeSelf: true) is { DataContext: PaletteCategoryViewModel } category)
        {
            category.IsExpanded = !category.IsExpanded;
        }
    }

    /// <summary>A category was opened: make the palette column wide enough for its entries.</summary>
    private void OnPaletteCategoryExpanded(object? sender, RoutedEventArgs e)
    {
        // The new entries do not exist on screen yet - they are created and measured in the next layout
        // pass. DispatcherPriority.Loaded runs after layout, when their sizes are known.
        Dispatcher.UIThread.Post(GrowPaletteToFitContent, DispatcherPriority.Loaded);
    }

    /// <summary>
    /// Widens (never narrows) the palette column to the width its content would like to have.
    /// The user can still drag the splitter afterwards; this only fixes "the text is cut off".
    /// </summary>
    private void GrowPaletteToFitContent()
    {
        // Measure with unlimited width = "how wide would you like to be?". A normal measure gets the
        // column's width as the limit, so cut-off text would never report its real width.
        PaletteTree.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double wanted = PaletteTree.DesiredSize.Width;
        PaletteTree.InvalidateMeasure(); // let the next layout pass measure it again with the real limit

        // + the panel's margins (8 + 8) and some room for the vertical scrollbar.
        double needed = Math.Ceiling(wanted + 16 + 14);
        ColumnDefinition column = LayoutGrid.ColumnDefinitions[0];
        double max = Bounds.Width * 0.45; // never let the palette swallow most of the window
        if (needed > column.ActualWidth)
        {
            column.Width = new GridLength(Math.Min(needed, max));
        }
    }

    private void OnPalettePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _palettePress = null;
        if (!e.GetCurrentPoint(PaletteTree).Properties.IsLeftButtonPressed)
        {
            return;
        }
        // Which palette entry is under the mouse? The event comes from some element INSIDE the item
        // (a TextBlock...), so walk up the visual tree to its TreeViewItem and take its DataContext.
        // Categories are TreeViewItems too, but their DataContext is not a PaletteItemViewModel.
        if ((e.Source as Visual)?.FindAncestorOfType<TreeViewItem>(includeSelf: true)?.DataContext is PaletteItemViewModel item)
        {
            _palettePress = e;
            _paletteDragItem = item;
            _palettePressPosition = e.GetPosition(PaletteTree);
        }
    }

    /// <summary>
    /// Starts the drag once the mouse moved a few pixels with the button down. Starting it already on
    /// the press would swallow ordinary clicks and break double-click (the OS drag loop takes over).
    /// "async void": an event handler, the accepted exception - so everything is inside try/catch.
    /// </summary>
    private async void OnPalettePointerMoved(object? sender, PointerEventArgs e)
    {
        if (_palettePress is not { } press || _paletteDragItem is not { } item)
        {
            return;
        }
        Point delta = e.GetPosition(PaletteTree) - _palettePressPosition;
        if (Math.Abs(delta.X) < 4 && Math.Abs(delta.Y) < 4)
        {
            return;
        }
        _palettePress = null; // start only once per press

        // The dragged data: the palette entry itself, in an in-process format (see DragFormats) - a node type or a
        // saved Python node, the drop creates whichever it is.
        var data = new DataTransfer();
        data.Add(DataTransferItem.Create(DragFormats.PaletteItem, item));
        try
        {
            // Completes when the user drops (on the canvas: EditorView.OnDrop) or cancels with Escape.
            await DragDrop.DoDragDropAsync(press, data, DragDropEffects.Copy);
        }
        catch (Exception ex)
        {
            if (DataContext is MainViewModel viewModel)
            {
                viewModel.Editor.StatusText = $"Drag and drop failed: {ex.Message}";
            }
        }
    }

    /// <summary>
    /// Double-click on a palette entry = "Add node". Buttons have a Command property for this, a
    /// TreeView double-click does not, so a small event handler forwards it to the same command.
    /// (On a category a double-click just expands it: AddNode cannot execute for a category.)
    /// The first click of the double-click has already selected the item, so CanExecute is true.
    /// </summary>
    private void OnPaletteDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is MainViewModel viewModel && viewModel.AddNodeCommand.CanExecute(null))
        {
            viewModel.AddNodeCommand.Execute(null);
        }
    }

    /// <summary>Help > Open log folder: the file manager at the log files, to attach one to a bug report.</summary>
    private async void OnOpenLogFolder(object? sender, RoutedEventArgs e)
    {
        try
        {
            System.IO.Directory.CreateDirectory(AppLog.Folder); // a session without errors may not have it yet
            await Launcher.LaunchDirectoryInfoAsync(new System.IO.DirectoryInfo(AppLog.Folder));
        }
        catch (Exception ex)
        {
            if (DataContext is MainViewModel viewModel)
            {
                viewModel.Editor.StatusText = $"Cannot open the log folder ({AppLog.Folder}): {ex.Message}";
            }
        }
    }

    /// <summary>Help > About: a modal window (ShowDialog) over this one. "async void": an event handler.</summary>
    private async void OnAbout(object? sender, RoutedEventArgs e)
    {
        try
        {
            await new AboutWindow().ShowDialog(this);
        }
        catch (Exception ex)
        {
            if (DataContext is MainViewModel viewModel)
            {
                viewModel.Editor.StatusText = $"Error: {ex.Message}";
                AppLog.Error("Window action failed", ex);
            }
        }
    }

    // Preview toolbar: the zoom belongs to the viewer control itself, so the buttons just call it.
    private void OnPreviewFit(object? sender, RoutedEventArgs e) => PreviewViewer.ZoomToFit();

    private void OnPreviewActualPixels(object? sender, RoutedEventArgs e) => PreviewViewer.ZoomToActualPixels();

    /// <summary>
    /// Closing with unsaved changes asks "Save changes?" first.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The Closing event must decide synchronously (e.Cancel), but the question is an async dialog.
    /// The usual trick: cancel this close, ask, and if the answer allows it, call Close() again -
    /// with a flag so the second attempt is not asked about again.
    /// </para>
    /// <para>
    /// "async void" is normally a bad idea (nobody can await it, exceptions crash the app), but an
    /// override/event handler that must return void is the one accepted place for it. That is why
    /// everything inside is wrapped in try/catch.
    /// </para>
    /// </remarks>
    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (_closeConfirmed || DataContext is not MainViewModel viewModel || !viewModel.Editor.IsDirty)
        {
            return;
        }

        e.Cancel = true;
        try
        {
            if (await viewModel.ConfirmDiscardChangesAsync())
            {
                _closeConfirmed = true;
                Close();
            }
        }
        catch (Exception ex)
        {
            viewModel.Editor.StatusText = $"Error: {ex.Message}";
            AppLog.Error("Window action failed", ex);
        }
    }

    /// <summary>The window is gone: release the cameras (their lights go off at once, not after the idle timeout).</summary>
    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        VisionNodes.Core.IO.CameraFeeds.CloseAll();
    }
}
