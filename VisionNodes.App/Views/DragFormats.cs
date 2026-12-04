using Avalonia.Input;
using VisionNodes.App.ViewModels;

namespace VisionNodes.App.Views;

/// <summary>Data formats for drag and drop inside the application.</summary>
/// <remarks>
/// Drag and drop carries data in named FORMATS (like the clipboard): a drop target asks "do you have
/// format X?" and takes the value if so. An IN-PROCESS format carries a .NET object as it is (no
/// serialization), so it only works within this application - exactly what dragging a palette entry
/// onto the canvas needs. Shared by the source (MainWindow, palette) and the target (EditorView).
/// </remarks>
public static class DragFormats
{
    /// <summary>A palette entry: a node type, or one of the user's saved Python nodes.</summary>
    public static readonly DataFormat<PaletteItemViewModel> PaletteItem =
        DataFormat.CreateInProcessFormat<PaletteItemViewModel>("VisionNodes.PaletteItem");
}
