using System.Threading.Tasks;
using Avalonia.Controls;
using VisionNodes.App.ViewModels;
using VisionNodes.App.Views;

namespace VisionNodes.App.Services;

/// <summary>Opens the review window of a Dataset node's annotations (the ViewModel must not create windows itself).</summary>
public interface IDatasetReviewWindowService
{
    /// <summary>Shows the review and returns when it is closed.</summary>
    Task ShowAsync(DatasetReviewViewModel review);
}

/// <summary>Avalonia implementation of <see cref="IDatasetReviewWindowService"/>.</summary>
/// <param name="owner">The main window.</param>
public sealed class DatasetReviewWindowService(Window owner) : IDatasetReviewWindowService
{
    // Modal, like the code editor: the graph cannot change under the review (it works on a snapshot taken when it
    // opened), and the node's parameter ViewModel the corrections are written through stays the same.
    public Task ShowAsync(DatasetReviewViewModel review) => new DatasetReviewWindow { DataContext = review }.ShowDialog(owner);
}
