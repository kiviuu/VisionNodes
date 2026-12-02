using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace VisionNodes.App.ViewModels.Editor;

/// <summary>
/// The wire that follows the mouse while the user drags from a connector, before it is dropped.
/// </summary>
/// <remarks>
/// Nodify drives it: when dragging starts it sets <see cref="Source"/> (the connector's DataContext,
/// i.e. our ConnectorViewModel), sets <see cref="IsVisible"/> and runs <see cref="StartCommand"/>;
/// when the mouse is released over another connector it sets <see cref="Target"/> and runs
/// <see cref="CompleteCommand"/>. In every case (also when cancelled) it sets IsVisible back to false,
/// which is therefore the reliable "drag ended" signal.
/// </remarks>
public partial class PendingConnectionViewModel(EditorViewModel editor) : ViewModelBase
{
    [ObservableProperty]
    public partial ConnectorViewModel? Source { get; set; }

    [ObservableProperty]
    public partial ConnectorViewModel? Target { get; set; }

    [ObservableProperty]
    public partial bool IsVisible { get; set; }

    [RelayCommand]
    private void Start(ConnectorViewModel? source)
    {
        if (source is not null)
        {
            editor.BeginConnectionDrag(source); // grey out the connectors that cannot accept this wire
        }
    }

    /// <param name="target">The connector under the mouse, or null when dropped on empty canvas.</param>
    [RelayCommand]
    private void Complete(ConnectorViewModel? target)
    {
        if (Source is null)
        {
            return;
        }
        if (target is not null)
        {
            editor.Connect(Source, target);
        }
        else
        {
            // Released over empty canvas: offer the node types that fit this wire (quick add).
            editor.WireDroppedOnCanvas(Source);
        }
    }

    partial void OnIsVisibleChanged(bool value)
    {
        if (!value)
        {
            editor.EndConnectionDrag();
        }
    }
}
