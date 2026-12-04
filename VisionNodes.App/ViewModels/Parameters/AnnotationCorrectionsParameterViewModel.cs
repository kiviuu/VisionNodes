using System;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using VisionNodes.Core.Algorithms;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.IO;
using VisionNodes.Core.Registry;

namespace VisionNodes.App.ViewModels.Parameters;

/// <summary>
/// A Dataset node's manual corrections (ParamKind.AnnotationCorrections): not typed, made in the review window - the
/// panel shows what there is and the button that opens the window. The reset arrow clears them all (one undo step).
/// </summary>
public sealed partial class AnnotationCorrectionsParameterViewModel(Node node, ParameterDescriptor descriptor, Action changed)
    : ParameterViewModel(node, descriptor, changed)
{
    /// <summary>The corrections stored in the node.</summary>
    public AnnotationCorrections Corrections =>
        Node is DatasetNode dataset ? dataset.ParsedCorrections : AnnotationCorrections.Parse((string?)GetValue());

    /// <summary>"12 reviewed - 5 objects corrected - 2 images left out", or what to do when there is nothing yet.</summary>
    public string Summary
    {
        get
        {
            AnnotationCorrections c = Corrections;
            if (c.Items.Count == 0)
            {
                return "None yet. Review the objects the pipeline finds, image by image - remove, fix or add them.";
            }
            return $"{c.ReviewedCount} reviewed · {c.EditCount} object{(c.EditCount == 1 ? "" : "s")} corrected · " +
                   $"{c.ExcludedCount} image{(c.ExcludedCount == 1 ? "" : "s")} left out";
        }
    }

    /// <summary>Opens the review window - set by the editor (a parameter does not know the graph or the windows).</summary>
    public Func<AnnotationCorrectionsParameterViewModel, Task>? OpenReview
    {
        get;
        set
        {
            field = value;
            ReviewCommand.NotifyCanExecuteChanged();
        }
    }

    private bool CanReview => OpenReview is not null;

    [RelayCommand(CanExecute = nameof(CanReview))]
    private Task ReviewAsync() => OpenReview?.Invoke(this) ?? Task.CompletedTask;

    /// <summary>
    /// Stores new corrections - through the normal parameter path: an undo step, the project counts as changed, and
    /// the node is computed again.
    /// </summary>
    public void Write(AnnotationCorrections corrections)
    {
        SetValue(corrections.ToJson(), nameof(Summary));
    }

    protected override void ReloadValue() => OnPropertyChanged(nameof(Summary));
}
