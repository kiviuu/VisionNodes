using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;

namespace VisionNodes.App.ViewModels.Editor;

/// <summary>
/// Anything placed on the canvas: a node or a frame. Nodify gets ONE collection of these (its
/// ItemsSource), so both can be selected, dragged and deleted together.
/// </summary>
/// <remarks>
/// The common base lets the item container (EditorView: NodeContainerTheme) bind Location and ZIndex
/// without knowing which kind of item it holds; the look comes from a DataTemplate per type.
/// </remarks>
public abstract partial class CanvasItemViewModel : ViewModelBase
{
    /// <summary>Top-left corner on the canvas. Two-way: Nodify writes it while the item is dragged.</summary>
    [ObservableProperty]
    public partial Point Location { get; set; }

    /// <summary>Drawing order: items with a higher value are drawn on top (and get the clicks first).</summary>
    public abstract int ZIndex { get; }
}
