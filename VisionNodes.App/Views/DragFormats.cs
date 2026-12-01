using Avalonia.Input;
using VisionNodes.Core.Registry;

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
    public static readonly DataFormat<NodeDescriptor> NodeType =
        DataFormat.CreateInProcessFormat<NodeDescriptor>("VisionNodes.NodeType");
}
