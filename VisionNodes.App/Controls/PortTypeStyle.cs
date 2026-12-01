using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Media;
using VisionNodes.Core.Model;

namespace VisionNodes.App.Controls;

/// <summary>Colour and human-readable name of each port type, in one place.</summary>
public static class PortTypeStyle
{
    /// <summary>
    /// The brush of a port type, from the application resources (App.axaml: PortImageBrush, ...).
    /// Looked up at runtime so the colours stay defined in XAML only.
    /// </summary>
    public static IBrush Brush(string typeName)
    {
        string key = typeName switch
        {
            nameof(PortType.Image) => "PortImageBrush",
            nameof(PortType.GrayImage) => "PortGrayBrush",
            nameof(PortType.BinaryMask) => "PortMaskBrush",
            nameof(PortType.Labels) => "PortLabelsBrush",
            nameof(PortType.Number) => "PortNumberBrush",
            nameof(PortType.Table) => "PortTableBrush",
            _ => ""
        };
        return Application.Current?.TryGetResource(key, Application.Current.ActualThemeVariant, out object? value) == true
               && value is IBrush brush
            ? brush
            : Brushes.Gray;
    }

    public static Color Color(string typeName) =>
        Brush(typeName) is ISolidColorBrush solid ? solid.Color : Colors.Gray;

    public static string DisplayName(PortType type) => type switch
    {
        PortType.Image => "Image",
        PortType.GrayImage => "Gray image",
        PortType.BinaryMask => "Mask",
        PortType.Labels => "Labels",
        PortType.Number => "Number",
        PortType.Table => "Table",
        _ => type.ToString()
    };

    public static string List(IEnumerable<PortType> types, string separator) =>
        string.Join(separator, types.Select(DisplayName));
}
