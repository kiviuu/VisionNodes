using System;
using System.Collections.Generic;

namespace VisionNodes.App.Controls;

/// <summary>
/// Ties several <see cref="ImageViewer"/>s together: zooming or panning one moves all the others the same way
/// (the comparison window's "side by side"). Give every viewer the same instance through its Link property.
/// </summary>
/// <remarks>
/// <para>
/// A plain object, not a control: in XAML it lives as a resource (<c>&lt;controls:ImageViewLink x:Key="..."/&gt;</c>)
/// and the viewers point to it with StaticResource. Each window loads its own resources, so every comparison
/// window gets its own link.
/// </para>
/// <para>
/// Weak references: the link must not keep a viewer alive after its window has closed.
/// </para>
/// </remarks>
public sealed class ImageViewLink
{
    private readonly List<WeakReference<ImageViewer>> _viewers = new();
    private bool _publishing;

    internal void Add(ImageViewer viewer)
    {
        if (!Contains(viewer))
        {
            _viewers.Add(new WeakReference<ImageViewer>(viewer));
        }
    }

    internal void Remove(ImageViewer viewer) =>
        _viewers.RemoveAll(w => !w.TryGetTarget(out ImageViewer? v) || v == viewer);

    /// <summary>A viewer's view changed: apply it to every other viewer of the link.</summary>
    internal void Publish(ImageViewer source, double zoom, double offsetX, double offsetY, bool fitToView)
    {
        // ApplyLinkedView does not publish again, but a guard makes a loop impossible by construction.
        if (_publishing)
        {
            return;
        }
        _publishing = true;
        try
        {
            foreach (WeakReference<ImageViewer> reference in _viewers)
            {
                if (reference.TryGetTarget(out ImageViewer? viewer) && viewer != source)
                {
                    viewer.ApplyLinkedView(zoom, offsetX, offsetY, fitToView);
                }
            }
        }
        finally
        {
            _publishing = false;
        }
    }

    private bool Contains(ImageViewer viewer) =>
        _viewers.Exists(w => w.TryGetTarget(out ImageViewer? v) && v == viewer);
}
