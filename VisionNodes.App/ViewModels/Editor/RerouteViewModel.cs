using System;
using System.Windows.Input;
using Avalonia;
using VisionNodes.App.Services;
using VisionNodes.Core.Model;
using VisionNodes.Core.Registry;

namespace VisionNodes.App.ViewModels.Editor;

/// <summary>
/// A reroute point on the canvas. A NodeViewModel like any other (selection, delete, copy, undo all work as for
/// nodes); its own type only so that the view can pick a different look by type: a small ring with one dot.
/// </summary>
public sealed class RerouteViewModel(Node node, NodeDescriptor descriptor, Point location, IFileDialogService dialogs,
    Action parameterChanged, ICommand exportCommand, ICommand compareCommand)
    : NodeViewModel(node, descriptor, location, dialogs, parameterChanged, exportCommand, compareCommand)
{
    /// <summary>Diameter of the ring the view draws (the point's centre is half of it from its corner).</summary>
    public const double Size = 34;

    /// <summary>Its one input (drawn under the output: both are the same dot).</summary>
    public ConnectorViewModel Input => Inputs[0];

    public ConnectorViewModel Output => Outputs[0];
}
