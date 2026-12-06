using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VisionNodes.App.Services;
using VisionNodes.Core.Batch;
using VisionNodes.Core.Nodes.IO;

namespace VisionNodes.App.ViewModels;

/// <summary>
/// The batch window: what will be processed, how many at a time, progress, the result.
/// </summary>
/// <remarks>
/// Created either with a plan (ready to run) or with the reason why the graph cannot be run yet -
/// the window then explains the problem instead of the editor's status bar, where it is easy to miss.
/// </remarks>
public sealed partial class BatchViewModel : ViewModelBase
{
    private readonly BatchPlan? _plan;

    public BatchViewModel(BatchPlan? plan, string? problem)
    {
        _plan = plan;
        Problem = problem;
        // HasFailures is computed from the collection, so it must be re-announced when the collection changes.
        Failures.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasFailures));
        if (plan is not null)
        {
            SourceText = plan.IsVideo
                ? $"{plan.Items.Count} frame(s) of {System.IO.Path.GetFileName(plan.Items[0].SourcePath)}"
                : $"{plan.Items.Count} image(s) from {plan.SourceFolder}";
            TargetText = (plan.Video is { } video
                             ? $"one {video.Format.ToString().ToUpperInvariant()} video at {video.FramesPerSecond:0.##} fps: {video.FilePath}"
                             : plan.SavesResults
                                 ? $"{FormatName(plan.Format)} files to {plan.OutputFolder}"
                                 : "no result images (the Output node has no folder)") +
                         (plan.CsvPath is null ? "" : $", measurements in {BatchPlan.CsvFileName}" +
                                                      (plan.SavesResults ? "" : " (in the data set's folder)")) +
                         // The split is planned before the run, so the window can show it before anything starts.
                         (plan.Dataset is { } dataset
                             ? $"; data set ({dataset.Format.ToString().ToUpperInvariant()}): {plan.Items.Count - dataset.ValidationCount} train" +
                               (dataset.AugmentedCount > 0 ? $" (+{dataset.AugmentedCount} augmented)" : "") +
                               $" / {dataset.ValidationCount} val to {dataset.Folder}"
                             : "");
            Total = plan.Items.Count;
            WarningText = string.Join(Environment.NewLine, plan.Warnings);
        }
    }

    /// <summary>What fails on every image but does not stop the run (BatchPlan.Warnings), one per line; "" = nothing.</summary>
    public string WarningText { get; } = "";

    public bool HasWarnings => WarningText.Length > 0;

    /// <summary>Why the graph cannot run (null = ready).</summary>
    public string? Problem { get; }

    public bool CanStart => _plan is not null;

    public string SourceText { get; } = "";

    public string TargetText { get; } = "";

    public string? OutputFolder => _plan?.OutputFolder;

    public int Total { get; }

    /// <summary>For the NumericUpDown: more workers than logical processors never helps.</summary>
    public int MaxParallelism { get; } = Environment.ProcessorCount;

    [ObservableProperty]
    public partial int Parallelism { get; set; } = BatchOptions.DefaultParallelism;

    [ObservableProperty]
    public partial int Completed { get; set; }

    [ObservableProperty]
    public partial string ProgressText { get; set; } = "";

    [ObservableProperty]
    public partial string ResultText { get; set; } = "";

    /// <summary>"file.png: reason", one line per failed image.</summary>
    public ObservableCollection<string> Failures { get; } = new();

    public bool HasFailures => Failures.Count > 0;

    /// <summary>
    /// [RelayCommand] on an async method taking a CancellationToken generates RunCommand (an
    /// AsyncRelayCommand) that passes a fresh token to every run. IncludeCancelCommand = true also
    /// generates RunCancelCommand, which cancels that token - the Cancel button binds to it.
    /// While the method runs, RunCommand.IsRunning is true and RunCommand cannot execute again.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanStart), IncludeCancelCommand = true)]
    private async Task RunAsync(CancellationToken cancellationToken)
    {
        Failures.Clear();
        Completed = 0;
        ResultText = "";
        ProgressText = "Starting...";

        // Progress<T> remembers the SynchronizationContext of the thread that CREATES it (here the UI
        // thread) and posts every Report there. The runner reports from a thread-pool thread, but this
        // lambda always runs on the UI thread, where touching bound properties is allowed.
        var progress = new Progress<BatchProgress>(p =>
        {
            Completed = p.Completed;
            ProgressText = $"{p.Completed} / {p.Total}" + (p.Failed > 0 ? $" · {p.Failed} failed" : "") + $" · {p.LastFile}";
        });

        try
        {
            BatchSummary summary = await BatchRunner.RunAsync(_plan!,
                new BatchOptions { MaxParallelism = Parallelism }, progress, cancellationToken);

            foreach (BatchFailure failure in summary.Failures)
            {
                Failures.Add($"{failure.Label}: {failure.Message}");
            }
            string time = $"{summary.Elapsed.TotalSeconds:0.0} s";
            ResultText = summary.Cancelled
                ? $"Cancelled after {summary.Completed} of {summary.Total} image(s) ({time})."
                : $"Done in {time}: {summary.Succeeded} saved" + (summary.Failed > 0 ? $", {summary.Failed} failed." : ".");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // E.g. measurements.csv is open in Excel (locked) or the folder is read-only.
            ResultText = $"Cannot run: {ex.Message}";
            AppLog.Warning("Batch run could not start", ex);
        }
    }

    private static string FormatName(ResultFormat format) => format.ToString().ToUpperInvariant();
}
