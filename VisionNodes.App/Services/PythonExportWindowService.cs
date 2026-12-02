using Avalonia.Controls;
using VisionNodes.App.ViewModels;
using VisionNodes.App.Views;

namespace VisionNodes.App.Services;

/// <summary>Opens the "Python export" window (the ViewModel must not create windows itself).</summary>
public interface IPythonExportWindowService
{
    void Show(PythonExportViewModel export);
}

/// <summary>Avalonia implementation of <see cref="IPythonExportWindowService"/>.</summary>
/// <param name="owner">The main window: the export window stays above it and closes with it.</param>
public sealed class PythonExportWindowService(Window owner) : IPythonExportWindowService
{
    // Non-modal (Show, not ShowDialog): the user can keep the script open next to the graph and export again.
    public void Show(PythonExportViewModel export) => new PythonExportWindow { DataContext = export }.Show(owner);
}
