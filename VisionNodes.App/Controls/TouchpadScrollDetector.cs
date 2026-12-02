using System;
using Avalonia.Input;

namespace VisionNodes.App.Controls;

/// <summary>
/// Mouse wheel or touchpad? Both arrive as the same wheel event and Avalonia does not say which device sent
/// it, so this is a heuristic - the one browsers and design tools use as well. Shared by the preview
/// (ImageViewer) and the node canvas (EditorView), so both understand the same gestures.
/// </summary>
/// <remarks>
/// <para>
/// A mouse wheel turns in whole notches: Delta.Y is exactly +1 or -1 and there is no sideways part.
/// A touchpad sends many small, fractional steps, often with a horizontal part (fingers never move perfectly
/// straight). So: a fraction or any X component = touchpad.
/// </para>
/// <para>
/// A fast swipe can produce a whole-number step too. One such step in the middle of a swipe must not suddenly
/// zoom, so anything arriving within <see cref="GestureGapMs"/> of a touchpad event still counts as touchpad.
/// The other way round, a mouse with a smooth (free-spinning) wheel also sends fractions and is taken for a
/// touchpad - for it Ctrl + wheel zooms.
/// </para>
/// <para>
/// One instance per control: it remembers when it last saw a touchpad event.
/// </para>
/// </remarks>
public sealed class TouchpadScrollDetector
{
    private const ulong GestureGapMs = 300; // events closer than this belong to the same swipe

    private ulong? _lastTouchpadScroll;

    /// <summary>Ctrl (Cmd on macOS) held: the user wants to zoom - also what a Windows touchpad pinch sends.</summary>
    public static bool IsZoomGesture(PointerWheelEventArgs e) =>
        (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0;

    /// <summary>True when the event most likely comes from two fingers on a touchpad.</summary>
    public bool IsTouchpadScroll(PointerWheelEventArgs e)
    {
        bool looksLikeTouchpad = e.Delta.X != 0 || e.Delta.Y != Math.Round(e.Delta.Y);
        if (looksLikeTouchpad)
        {
            _lastTouchpadScroll = e.Timestamp;
            return true;
        }
        return _lastTouchpadScroll is { } last && e.Timestamp - last < GestureGapMs;
    }
}
