using System.Collections.Generic;
using System.Linq;
using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;
using VisionNodes.App.Controls;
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

        if (isInput)
        {
            // An input is drawn with EVERY type it accepts (Image input: blue + gray + yellow) - fixed.
            IReadOnlyList<PortType> accepted = port.Type.AcceptedTypes();
            DotTypes = accepted.Select(t => t.ToString()).ToList();
            ToolTipText = $"Accepts: {PortTypeStyle.List(accepted, ", ")}";
        }
        // Outputs get DotTypes / ToolTipText from OnTypeNameChanged, which this assignment triggers.
        TypeName = port.Type.ToString();

        if (IsAddPort)
        {
            DotTypes = []; // PortDot draws "+" for no type
            ToolTipText = isInput
                ? "Drop a wire here: the group gets a new output, named and typed after the wire"
                : "Drop a wire here: the group gets a new input, named and typed after the input it feeds";
        }
    }

    /// <summary>Port id of the "+" connector (no such port exists in Core - it is only a drop target).</summary>
    public const string AddPortId = "+";

    /// <summary>
    /// The "+" of a group's input / output connection point: a wire dropped here creates a new port of the group
    /// (EditorViewModel.Groups.cs). Only on the canvas, never in Core.
    /// </summary>
    public bool IsAddPort => Port.Id == AddPortId;

    public NodeViewModel Node { get; }

    public PortDefinition Port { get; }

    public bool IsInput { get; }

    public string Title => Port.DisplayName;

    /// <summary>
    /// For inputs the declared type; for outputs the CURRENT type, which the editor updates after every
    /// change of the wires (EditorViewModel.RefreshConnectors). Wires take their colour from it.
    /// </summary>
    [ObservableProperty]
    public partial string TypeName { get; set; }

    /// <summary>Colours of the circle: accepted types for an input, the current type for an output.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<string> DotTypes { get; set; } = [];

    [ObservableProperty]
    public partial string ToolTipText { get; set; } = "";

    /// <summary>
    /// Centre of the connector in canvas coordinates. The VIEW writes it (Nodify measures where the
    /// circle ended up after layout and while the node is dragged); wires read it to know where to
    /// start and end. Data flows view -> ViewModel -> other views.
    /// </summary>
    [ObservableProperty]
    public partial Point Anchor { get; set; }

    /// <summary>Filled circle when a wire is attached, a ring otherwise.</summary>
    [ObservableProperty]
    public partial bool IsConnected { get; set; }

    /// <summary>
    /// True while a wire is being dragged and this connector could NOT accept it (wrong direction,
    /// incompatible type, would create a cycle...). The view greys it out and ignores drops on it.
    /// </summary>
    [ObservableProperty]
    public partial bool IsDimmed { get; set; }

    /// <summary>True while a wire is being dragged and this connector WOULD accept it: shown with a halo.</summary>
    [ObservableProperty]
    public partial bool IsHighlighted { get; set; }

    partial void OnTypeNameChanged(string value)
    {
        if (IsInput || IsAddPort)
        {
            return;
        }
        DotTypes = [value];
        string type = PortTypeStyle.DisplayName(System.Enum.Parse<PortType>(value));
        if (!Port.FollowsInputs)
        {
            ToolTipText = type;
            return;
        }
        // "follows input 'Image'" or "follows inputs 'A', 'B'".
        string inputs = string.Join(", ", Port.TypeSources.Select(id => $"'{Node.Node.FindInput(id)!.DisplayName}'"));
        ToolTipText = $"{type} (follows input{(Port.TypeSources.Count > 1 ? "s" : "")} {inputs})";
    }
}
