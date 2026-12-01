using System;
using System.Collections.Generic;
using System.Globalization;
using Avalonia;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace VisionNodes.App.Controls;

/// <summary>
/// Colour of a wire: the colour of the data it carries, fading into the colour of the input when the
/// two differ - e.g. a mask (yellow) plugged into an Image input (blue) shows "mask used as an image".
/// </summary>
/// <remarks>
/// A MULTI-value converter: it combines several bound values (types and both end points) into one
/// result (a brush). The gradient runs from the wire's start to its end in the same coordinates the
/// wire is drawn in (Nodify builds the curve straight from these two anchor points), so the colours
/// sit at the right ends, also while nodes are being dragged.
/// </remarks>
public sealed class WireBrushConverter : IMultiValueConverter
{
    public static readonly WireBrushConverter Instance = new();

    public object? Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture)
    {
        // List pattern: exactly four values of these types, otherwise "no value" (keep the theme default).
        if (values is not [string sourceType, string inputType, Point from, Point to])
        {
            return AvaloniaProperty.UnsetValue;
        }
        if (sourceType == inputType)
        {
            return PortTypeStyle.Brush(sourceType);
        }

        return new LinearGradientBrush
        {
            // Absolute units: real coordinates instead of fractions of the control's size.
            StartPoint = new RelativePoint(from, RelativeUnit.Absolute),
            EndPoint = new RelativePoint(to, RelativeUnit.Absolute),
            GradientStops =
            {
                new GradientStop(PortTypeStyle.Color(sourceType), 0.35), // mostly the data's own colour
                new GradientStop(PortTypeStyle.Color(inputType), 1)
            }
        };
    }
}
