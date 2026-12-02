using System.Collections.Generic;
using Avalonia.Controls;
using VisionNodes.App.ViewModels;
using VisionNodes.App.Views;

namespace VisionNodes.App.Services;

/// <summary>Opens comparison windows (same idea as <see cref="IFileDialogService"/>: ViewModels do not create windows).</summary>
public interface ICompareWindowService
{
    /// <summary>Shows the window of <paramref name="comparison"/>, or brings it to the front if it is already open.</summary>
    void ShowOrActivate(CompareViewModel comparison);
}

/// <summary>Avalonia implementation of <see cref="ICompareWindowService"/>.</summary>
/// <param name="owner">The main window: comparison windows stay above it and close with it.</param>
public sealed class CompareWindowService(Window owner) : ICompareWindowService
{
    private readonly Dictionary<CompareViewModel, CompareWindow> _open = new();

    public void ShowOrActivate(CompareViewModel comparison)
    {
        if (_open.TryGetValue(comparison, out CompareWindow? existing))
        {
            existing.Activate();
            return;
        }
        var window = new CompareWindow { DataContext = comparison };
        window.Closed += (_, _) => _open.Remove(comparison);
        _open.Add(comparison, window);
        // Show(owner), NOT ShowDialog: non-modal, the editor stays usable. An OWNED window is always drawn
        // above its owner and is minimised and closed together with it.
        window.Show(owner);
    }
}
