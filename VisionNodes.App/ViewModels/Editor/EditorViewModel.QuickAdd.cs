using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using CommunityToolkit.Mvvm.Input;
using VisionNodes.Core.Model;
using VisionNodes.Core.Registry;

namespace VisionNodes.App.ViewModels.Editor;

// Quick add: the node search box on the canvas (Space / Tab, the canvas menu, or a wire dropped on empty canvas).
public partial class EditorViewModel
{
    // A wire released closer than this (canvas units) to where it started was a click on the connector,
    // not a drag: no search box then.
    private const double MinimumWireDrag = 25;

    /// <summary>The search box (created in the constructor; the view binds a Popup to it).</summary>
    public QuickAddViewModel QuickAdd { get; }

    /// <summary>Opens the search box at <paramref name="location"/> (canvas coordinates).</summary>
    /// <param name="source">The connector a wire was dragged from: the new node gets connected to it.</param>
    public void OpenQuickAdd(Point location, ConnectorViewModel? source = null)
    {
        PortType? sourceType = source is null ? null : WireType(source);
        // Canvas -> view coordinates (the popup is placed relative to the canvas control): the inverse of what
        // Nodify does to draw the graph - shift by the viewport origin, then scale by the zoom.
        Point inView = (location - ViewportLocation) * ViewportZoom;
        QuickAdd.Open(location, new Rect(inView, new Size(1, 1)), source, sourceType);
    }

    /// <summary>Canvas menu "Search nodes...": the box at the point that was right-clicked.</summary>
    [RelayCommand]
    private void OpenQuickAddAtMenuLocation() => OpenQuickAdd(MenuLocation);

    /// <summary>
    /// A wire was released on empty canvas (PendingConnectionViewModel): offer the node types that fit it.
    /// </summary>
    public void WireDroppedOnCanvas(ConnectorViewModel source)
    {
        if (source.IsAddPort)
        {
            return; // a "+" carries no type yet: there is nothing to search for
        }
        Point delta = PointerLocation - source.Anchor;
        if (Math.Sqrt(delta.X * delta.X + delta.Y * delta.Y) < MinimumWireDrag)
        {
            return; // just a click on the connector
        }
        OpenQuickAdd(PointerLocation, source);
    }

    /// <summary>The type of data a wire from <paramref name="connector"/> carries (or, for an input, expects).</summary>
    private PortType WireType(ConnectorViewModel connector) => connector.IsInput
        ? connector.Port.Type
        : _graph.GetOutputType(connector.Node.Node.Id, connector.Port.Id); // current type: follows the inputs

    /// <summary>
    /// Called by the search box: adds the chosen entry's node (a node type, or a saved Python node) and, when it came
    /// from a wire, connects it.
    /// </summary>
    private void AddFromQuickAdd(PaletteItemViewModel item, Point location, ConnectorViewModel? source)
    {
        // The wire's node may have been deleted meanwhile (the box stays open while the user thinks).
        if (source is not null && !Nodes.Contains(source.Node))
        {
            source = null;
        }

        // Without a wire the node's corner goes where the box was opened. With a wire the connected side faces
        // it: dragged from an output, the new node starts at the drop point (its inputs are on the left);
        // dragged backwards from an input, the new node ends there. 40 = roughly from the top of a node to its
        // first connector, so the wire comes out straight.
        const double NodeWidth = 170, ConnectorOffset = 40;
        Point at = source switch
        {
            null => location,
            { IsInput: false } => new Point(location.X, location.Y - ConnectorOffset),
            _ => new Point(location.X - NodeWidth, location.Y - ConnectorOffset)
        };

        Edit($"Add {item.DisplayName}", () =>
        {
            NodeViewModel added = AddNode(item.Create(), at);
            if (source is not null)
            {
                ConnectNewNode(source, added);
            }
        });
    }

    /// <summary>
    /// Connects a freshly added node to the wire it was created from: the best-fitting port first (exact type
    /// first), and the first one the graph really accepts (a wider type may break something further down).
    /// </summary>
    private void ConnectNewNode(ConnectorViewModel source, NodeViewModel added)
    {
        PortType type = WireType(source);
        IEnumerable<string> portIds = (source.IsInput
                ? PortMatching.OutputsFeeding(added.Node, type)
                : PortMatching.InputsAccepting(added.Node, type))
            .Select(p => p.Id);
        IReadOnlyList<ConnectorViewModel> connectors = source.IsInput ? added.Outputs : added.Inputs;

        foreach (string portId in portIds)
        {
            ConnectorViewModel connector = connectors.First(c => c.Port.Id == portId);
            if (CanConnect(source, connector))
            {
                ConnectCore(source, connector);
                return;
            }
        }
        StatusText = $"Added '{added.Title}', but it cannot be connected to '{source.Title}' here.";
    }
}
