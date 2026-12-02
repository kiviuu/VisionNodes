using System.Threading.Tasks;
using Avalonia.Media.Imaging;

namespace VisionNodes.App.Services;

/// <summary>The system clipboard, as far as the ViewModels need it.</summary>
/// <remarks>
/// Like <see cref="IFileDialogService"/>: the clipboard belongs to a window (TopLevel), which a ViewModel
/// must not know. The ViewModel asks this interface; the composition root (App) hands in the real one.
/// </remarks>
public interface IClipboardService
{
    /// <summary>
    /// Puts an image on the clipboard, replacing what was there; other programs can then paste it.
    /// The clipboard may read <paramref name="image"/> later (when something is pasted), so the caller
    /// must keep it alive until it puts something else on the clipboard.
    /// </summary>
    Task SetImageAsync(Bitmap image);

    /// <summary>Puts text on the clipboard (e.g. an exported Python script).</summary>
    Task SetTextAsync(string text);
}
