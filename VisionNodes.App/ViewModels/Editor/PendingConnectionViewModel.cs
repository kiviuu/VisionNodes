using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace VisionNodes.App.ViewModels.Editor;

/// <summary>
/// The wire that follows the mouse while the user drags from a connector, before it is dropped.
/// </summary>
/// <remarks>
/// Nodify drives it: when dragging starts it sets <see cref="Source"/> (the connector's DataContext,
/// i.e. our ConnectorViewModel) and runs <see cref="StartCommand"/>; when the mouse is released over
/// another connector it sets <see cref="Target"/> and runs <see cref="CompleteCommand"/>.
/// The commands live here (not on the editor) so the XAML template can bind to them directly.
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
    private void Start(ConnectorViewModel? source) => IsVisible = true;

    /// <param name="target">The connector under the mouse, or null when dropped on empty canvas.</param>
    [RelayCommand]
    private void Complete(ConnectorViewModel? target)
    {
        IsVisible = false;
        if (Source is not null && target is not null)
        {
            editor.Connect(Source, target);
        }
    }
}
