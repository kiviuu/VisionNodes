using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;
using VisionNodes.Core.Model;

namespace VisionNodes.App.ViewModels.Editor;

/// <summary>One port of a node as shown on the canvas (a little circle you drag wires from).</summary>
public partial class ConnectorViewModel : ViewModelBase
{
    public ConnectorViewModel(NodeViewModel node, PortDefinition port, bool isInput)
    {
        Node = node;
        Port = port;
        IsInput = isInput;
        TypeName = port.Type.ToString();
    }

    public NodeViewModel Node { get; }

    public PortDefinition Port { get; }

    public bool IsInput { get; }

    public string Title => Port.DisplayName;

    /// <summary>
    /// Type name shown as a tooltip and used for the colour (connector and wire). For inputs it is the
    /// declared type; for an output that follows its input (Gaussian blur, Morphology) it is the CURRENT
    /// type, which the editor updates after every change of the wires (EditorViewModel.RefreshConnectors).
    /// </summary>
    [ObservableProperty]
    public partial string TypeName { get; set; }

    /// <summary>
    /// Centre of the connector in canvas coordinates. The VIEW writes it (Nodify measures where the
    /// circle ended up after layout and while the node is dragged); wires read it to know where to
    /// start and end. Data flows view -> ViewModel -> other views.
    /// </summary>
    [ObservableProperty]
    public partial Point Anchor { get; set; }

    /// <summary>Filled circle when a wire is attached, hollow otherwise.</summary>
    [ObservableProperty]
    public partial bool IsConnected { get; set; }

    /// <summary>
    /// True while a wire is being dragged and this connector could NOT accept it (wrong direction,
    /// incompatible type, would create a cycle...). The view greys it out and ignores drops on it.
    /// </summary>
    [ObservableProperty]
    public partial bool IsDimmed { get; set; }
}
