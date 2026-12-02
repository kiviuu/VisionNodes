using System;
using System.Collections.Generic;
using System.Globalization;
using Avalonia;
using Avalonia.Data.Converters;

namespace VisionNodes.App.Controls;

/// <summary>
/// Moves a popup's anchor so that the WHOLE popup stays inside its target control (the canvas), sticking to
/// the nearest edge instead of sticking out of the window.
/// </summary>
/// <remarks>
/// <para>
/// Avalonia only keeps a popup on the SCREEN: near the bottom of the screen it flips the popup above the
/// anchor, which can push it over the menu bar or out of the main window. Here the anchor is clamped
/// beforehand, so the popup's top-left corner lands where the popup fits into the target's bounds.
/// </para>
/// <para>
/// A MultiBinding passes: [0] the wanted anchor (Rect, target coordinates), [1] the target's Bounds,
/// [2] the popup's width, [3] the popup's MAXIMUM height (its real height depends on the content; planning
/// for the maximum keeps it inside even when the list grows while typing).
/// </para>
/// </remarks>
public sealed class PopupInsideConverter : IMultiValueConverter
{
    /// <summary>Distance kept from the target's edges.</summary>
    private const double Margin = 8;

    public static readonly PopupInsideConverter Instance = new();

    public object? Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture)
    {
        // A binding that is not resolved yet delivers UnsetValue instead of a Rect: then nothing is moved.
        if (values.Count < 4 || values[0] is not Rect anchor || values[1] is not Rect target
            || values[2] is not double width || values[3] is not double height)
        {
            return values.Count > 0 && values[0] is Rect unchanged ? unchanged : AvaloniaProperty.UnsetValue;
        }
        // Bounds is relative to the PARENT, the anchor relative to the target itself: only the size counts.
        double x = Clamp(anchor.X, Margin, target.Width - width - Margin);
        double y = Clamp(anchor.Y, Margin, target.Height - height - Margin);
        return new Rect(x, y, anchor.Width, anchor.Height);
    }

    /// <summary>Math.Clamp, but a target smaller than the popup gives the low edge (top / left) instead of throwing.</summary>
    private static double Clamp(double value, double low, double high) =>
        high < low ? low : Math.Clamp(value, low, high);
}
