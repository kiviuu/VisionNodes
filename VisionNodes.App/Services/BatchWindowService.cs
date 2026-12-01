using System.Threading.Tasks;
using Avalonia.Controls;
using VisionNodes.App.ViewModels;
using VisionNodes.App.Views;

namespace VisionNodes.App.Services;

/// <summary>Opens the batch window, as seen by ViewModels (same idea as IFileDialogService).</summary>
public interface IBatchWindowService
{
    /// <summary>Shows the window modally; completes when it is closed.</summary>
    Task ShowAsync(BatchViewModel viewModel);
}

/// <summary>Avalonia implementation of <see cref="IBatchWindowService"/>.</summary>
/// <param name="owner">
/// The main window. Modal: the graph cannot be edited while a batch runs (the run works on a snapshot
/// anyway, but changing the pipeline in the middle of a run would only confuse).
/// </param>
public sealed class BatchWindowService(Window owner) : IBatchWindowService
{
    public Task ShowAsync(BatchViewModel viewModel) =>
        new BatchWindow { DataContext = viewModel }.ShowDialog(owner);
}
