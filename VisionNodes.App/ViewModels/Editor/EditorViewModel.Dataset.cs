using System.Threading.Tasks;
using VisionNodes.App.Services;
using VisionNodes.App.ViewModels.Parameters;
using VisionNodes.Core.Batch;

namespace VisionNodes.App.ViewModels.Editor;

// The Dataset node's review window: correcting what the pipeline found, image by image.
public partial class EditorViewModel
{
    private readonly IDatasetReviewWindowService _datasetReview;

    /// <summary>
    /// "Review annotations..." in a Dataset node's parameters: the same items a batch run would write (the same checks
    /// first - a missing folder or source says so here, in the status bar), each computed on a copy of the graph.
    /// </summary>
    private async Task OpenDatasetReviewAsync(AnnotationCorrectionsParameterViewModel corrections)
    {
        DatasetReview? review = DatasetReview.TryCreate(_rootGraph.CreateSnapshot(), out string? problem);
        if (review is null)
        {
            StatusText = $"Cannot review the annotations: {problem}";
            return;
        }
        using var viewModel = new DatasetReviewViewModel(review, corrections);
        await _datasetReview.ShowAsync(viewModel);
    }
}
