using System.Threading.Tasks;
using Avalonia.Controls;
using VisionNodes.App.ViewModels;
using VisionNodes.App.Views;

namespace VisionNodes.App.Services;

/// <summary>Opens the parameter sweep window, as seen by ViewModels.</summary>
public interface ISweepWindowService
{
    /// <summary>Shows the window modally; completes when it is closed.</summary>
    Task ShowAsync(SweepViewModel viewModel);
}

/// <summary>Avalonia implementation of <see cref="ISweepWindowService"/>; modal like the batch window.</summary>
public sealed class SweepWindowService(Window owner) : ISweepWindowService
{
    public Task ShowAsync(SweepViewModel viewModel) =>
        new SweepWindow { DataContext = viewModel }.ShowDialog(owner);
}
