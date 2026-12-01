using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using VisionNodes.App.ViewModels;
using VisionNodes.Core.Registry;

namespace VisionNodes.App.Views;

public partial class MainWindow : Window
{
    private bool _closeConfirmed;

    // Palette drag: the press is remembered, the drag starts only once the mouse has really moved.
    private PointerPressedEventArgs? _palettePress;
    private NodeDescriptor? _paletteDragItem;
    private Point _palettePressPosition;

    public MainWindow()
    {
        InitializeComponent();

        // handledEventsToo: ListBoxItem handles the press itself (to select the item), so a normal
        // handler would not be called.
        PaletteList.AddHandler(PointerPressedEvent, OnPalettePointerPressed, RoutingStrategies.Bubble, handledEventsToo: true);
        PaletteList.AddHandler(PointerMovedEvent, OnPalettePointerMoved, RoutingStrategies.Bubble, handledEventsToo: true);
        PaletteList.AddHandler(PointerReleasedEvent, (_, _) => _palettePress = null, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    private void OnPalettePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _palettePress = null;
        if (!e.GetCurrentPoint(PaletteList).Properties.IsLeftButtonPressed)
        {
            return;
        }
        // Which palette entry is under the mouse? The event comes from some element INSIDE the item
        // (a TextBlock...), so walk up the visual tree to its ListBoxItem and take its DataContext.
        if ((e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is NodeDescriptor item)
        {
            _palettePress = e;
            _paletteDragItem = item;
            _palettePressPosition = e.GetPosition(PaletteList);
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
        Point delta = e.GetPosition(PaletteList) - _palettePressPosition;
        if (Math.Abs(delta.X) < 4 && Math.Abs(delta.Y) < 4)
        {
            return;
        }
        _palettePress = null; // start only once per press

        // The dragged data: the NodeDescriptor itself, in an in-process format (see DragFormats).
        var data = new DataTransfer();
        data.Add(DataTransferItem.Create(DragFormats.NodeType, item));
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
    /// ListBox double-click does not, so a small event handler forwards it to the same command.
    /// The first click of the double-click has already selected the item, so CanExecute is true.
    /// </summary>
    private void OnPaletteDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is MainViewModel viewModel && viewModel.AddNodeCommand.CanExecute(null))
        {
            viewModel.AddNodeCommand.Execute(null);
        }
    }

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
        }
    }
}
