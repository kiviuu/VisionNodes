using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VisionNodes.App.Services;
using VisionNodes.App.ViewModels.Editor;
using VisionNodes.Core.Nodes.IO;
using VisionNodes.Core.Registry;

namespace VisionNodes.App.ViewModels;

/// <summary>
/// The main window: palette and toolbar around the node editor.
/// All graph logic lives in <see cref="EditorViewModel"/>.
/// </summary>
public partial class MainViewModel : ViewModelBase
{
    private readonly IFileDialogService _fileDialogs;

    public MainViewModel(NodeRegistry registry, IFileDialogService fileDialogs)
    {
        _fileDialogs = fileDialogs;
        // Every node type except Output: there is exactly one, created by the editor and never deleted.
        Palette = registry.Nodes.Where(d => d.NodeType != typeof(OutputNode)).ToList();
        Editor = new EditorViewModel(registry, fileDialogs);
    }

    public EditorViewModel Editor { get; }

    public IReadOnlyList<NodeDescriptor> Palette { get; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddNodeCommand))]
    public partial NodeDescriptor? SelectedPaletteItem { get; set; }

    [RelayCommand(CanExecute = nameof(CanAddNode))]
    private void AddNode() => Editor.AddNode(SelectedPaletteItem!);

    private bool CanAddNode() => SelectedPaletteItem is not null;

    [RelayCommand]
    private async Task OpenImageAsync()
    {
        string? path = await _fileDialogs.OpenImageAsync();
        if (path is not null)
        {
            Editor.OpenImage(path);
        }
    }
}
