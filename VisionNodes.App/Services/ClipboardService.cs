using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Media.Imaging;

namespace VisionNodes.App.Services;

/// <summary>Avalonia implementation of <see cref="IClipboardService"/>.</summary>
/// <param name="topLevel">The window whose clipboard is used (every TopLevel gives access to the system one).</param>
public sealed class ClipboardService(TopLevel topLevel) : IClipboardService
{
    public async Task SetImageAsync(Bitmap image)
    {
        // TopLevel.Clipboard is null on platforms without a clipboard (e.g. some browser sandboxes).
        IClipboard clipboard = topLevel.Clipboard
                               ?? throw new NotSupportedException("This platform has no clipboard.");

        // SetBitmapAsync (Avalonia 12): one call, and Avalonia offers the image in the formats every OS
        // expects (a DIB / PNG on Windows, an image on the macOS pasteboard, image/png on Linux).
        await clipboard.SetBitmapAsync(image);

        // Windows only (a no-op elsewhere): hand the data over to the system NOW. Without it the image
        // would disappear from the clipboard when VisionNodes closes.
        await clipboard.FlushAsync();
    }

    public async Task SetTextAsync(string text)
    {
        IClipboard clipboard = topLevel.Clipboard
                               ?? throw new NotSupportedException("This platform has no clipboard.");
        await clipboard.SetTextAsync(text);
        await clipboard.FlushAsync(); // as above: keep it after VisionNodes closes
    }
}
