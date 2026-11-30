using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VisionNodes.App.Imaging;
using VisionNodes.App.Services;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.IO;
using VisionNodes.Core.Registry;

namespace VisionNodes.App.ViewModels;

/// <summary>
/// State and behaviour of the main window: a linear pipeline (load -> step -> step ...)
/// built on top of a Core <see cref="Graph"/>, previewed live through <see cref="EvaluationSession"/>.
/// </summary>
/// <remarks>
/// A list instead of a node editor on purpose: it exercises the whole Core API (registry,
/// graph, async evaluation, reports) with the simplest possible UI. The node canvas comes later
/// and will reuse everything below the view.
/// </remarks>
public partial class MainViewModel : ViewModelBase
{
    private readonly NodeRegistry _registry;
    private readonly IFileDialogService _fileDialogs;
    private readonly Graph _graph = new();
    private readonly EvaluationSession _session = new(thumbnailSize: 128);

    public MainViewModel(NodeRegistry registry, IFileDialogService fileDialogs)
    {
        _registry = registry;
        _fileDialogs = fileDialogs;

        // Palette = nodes that can follow another step, i.e. have at least one input.
        // Ports live on instances, not on descriptors, so a throwaway instance is created to look.
        Palette = registry.Nodes.Where(d => d.Create().Inputs.Count > 0).ToList();
    }

    public IReadOnlyList<NodeDescriptor> Palette { get; }

    /// <summary>
    /// ObservableCollection raises CollectionChanged on Add/Remove, so a ListBox bound to it
    /// updates itself. A plain List would not: the UI would never see new items.
    /// </summary>
    public ObservableCollection<PipelineStepViewModel> Steps { get; } = new();

    // NotifyCanExecuteChangedFor: re-evaluate AddStepCommand.CanExecute whenever the selection
    // changes, so the "Add step" button enables/disables itself.
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddStepCommand))]
    public partial NodeDescriptor? SelectedPaletteItem { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveStepCommand))]
    public partial PipelineStepViewModel? SelectedStep { get; set; }

    /// <summary>Full-resolution image of the selected step.</summary>
    [ObservableProperty]
    public partial Bitmap? Preview { get; set; }

    [ObservableProperty]
    public partial string StatusText { get; set; } = "Open an image to start.";

    // ---- commands ----
    // [RelayCommand] generates a public ICommand property named after the method without "Async":
    // OpenImageAsync -> OpenImageCommand. Buttons bind to it with Command="{Binding OpenImageCommand}".
    // For an async method it generates an AsyncRelayCommand, which also disables the button while
    // the previous execution is still running (no double-click problems).

    [RelayCommand]
    private async Task OpenImageAsync()
    {
        string? path = await _fileDialogs.OpenImageAsync();
        if (path is null)
        {
            return; // user cancelled the dialog
        }

        if (Steps.Count == 0)
        {
            AddStepToGraph(new LoadImageNode());
            AddStepCommand.NotifyCanExecuteChanged(); // "Add step" needs at least one step
        }

        // Steps[0] is always the Load step. Setting the path bumps Node.Version, so the
        // evaluation cache knows that this node and everything after it must be recomputed.
        ((LoadImageNode)Steps[0].Node).FilePath = path;
        Steps[0].ReloadParameters(); // the path was set behind the panel's back: let it re-read
        SelectedStep ??= Steps[0];
        RequestRefresh();
    }

    [RelayCommand(CanExecute = nameof(CanAddStep))]
    private void AddStep()
    {
        NodeDescriptor descriptor = SelectedPaletteItem!;
        Node previous = Steps[^1].Node;
        Node node = descriptor.Create();

        // Connect the last step's output to the new step's input. If the types do not match
        // (e.g. a mask-only node after a color image), undo and tell the user why - the reason
        // comes straight from Core's ConnectResult.
        _graph.AddNode(node);
        ConnectResult result = _graph.Connect(previous.Id, previous.Outputs[0].Id, node.Id, node.Inputs[0].Id);
        if (!result.IsSuccess)
        {
            _graph.RemoveNode(node.Id);
            StatusText = $"Cannot add '{descriptor.DisplayName}': {result.Message}";
            return;
        }

        var step = CreateStep(node, descriptor);
        Steps.Add(step);
        SelectedStep = step;
        RequestRefresh();
    }

    private bool CanAddStep() => SelectedPaletteItem is not null && Steps.Count > 0;

    [RelayCommand(CanExecute = nameof(CanRemoveStep))]
    private void RemoveStep()
    {
        PipelineStepViewModel step = SelectedStep!;
        int index = Steps.IndexOf(step);

        _graph.RemoveNode(step.Node.Id); // also removes its connections
        Steps.RemoveAt(index);
        step.Dispose();

        // Keep the chain connected: link the previous step to the next one. If the types do not
        // match, the next step simply stays unconnected and shows up as "Skipped".
        if (index < Steps.Count)
        {
            Node before = Steps[index - 1].Node;
            Node after = Steps[index].Node;
            _graph.Connect(before.Id, before.Outputs[0].Id, after.Id, after.Inputs[0].Id);
        }

        SelectedStep = Steps[Math.Min(index, Steps.Count - 1)];
        RequestRefresh();
    }

    // The Load step (index 0) cannot be removed: every pipeline needs a source.
    private bool CanRemoveStep() => SelectedStep is not null && Steps.IndexOf(SelectedStep) > 0;

    // Generated hook for SelectedStep: a different step means a different full-resolution preview.
    partial void OnSelectedStepChanged(PipelineStepViewModel? value) => RequestRefresh();

    partial void OnPreviewChanged(Bitmap? oldValue, Bitmap? newValue) => oldValue?.Dispose();

    // ---- evaluation ----

    private void AddStepToGraph(Node node)
    {
        _graph.AddNode(node);
        Steps.Add(CreateStep(node, _registry.GetDescriptor(node)));
    }

    // Every parameter edit ends in RequestRefresh. Passing a method as an Action ("method group")
    // lets the step call back into this ViewModel without knowing anything about it.
    private PipelineStepViewModel CreateStep(Node node, NodeDescriptor descriptor) =>
        new(node, descriptor, _fileDialogs, RequestRefresh);

    private bool _refreshQueued;

    /// <summary>
    /// Schedules ONE evaluation after the current UI work, however many times it is called.
    /// </summary>
    /// <remarks>
    /// <para>
    /// One user action often triggers several requests: AddStep adds a step, changes SelectedStep
    /// (whose hook requests a refresh) and requests one itself. Without coalescing the first
    /// evaluation would start only to be cancelled a microsecond later.
    /// </para>
    /// <para>
    /// Dispatcher.UIThread.Post puts a job into the UI thread's queue. It runs after the code that
    /// is executing now has finished (the whole command handler). DispatcherPriority.Background
    /// means "after input and rendering", so the UI stays responsive.
    /// </para>
    /// <para>
    /// The discard "_ =" says "I deliberately do not await this task" (fire and forget). That is
    /// safe only because RefreshAsync catches every exception itself. An "async void" method would
    /// be the other option, but an exception escaping it crashes the application.
    /// </para>
    /// </remarks>
    private void RequestRefresh()
    {
        if (_refreshQueued)
        {
            return;
        }
        _refreshQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _refreshQueued = false;
            _ = RefreshAsync();
        }, DispatcherPriority.Background);
    }

    private async Task RefreshAsync()
    {
        if (Steps.Count == 0)
        {
            return;
        }

        StatusText = "Processing...";
        try
        {
            // The snapshot is taken synchronously inside EvaluateAsync (we are on the UI thread),
            // the work runs on the thread pool, and because this await has no ConfigureAwait(false),
            // Avalonia's SynchronizationContext brings us BACK to the UI thread afterwards.
            // That is why the lines below may freely touch bound properties.
            using EvaluationReport? report = await _session.EvaluateAsync(_graph, SelectedStep?.PreviewOutput);
            if (report is null)
            {
                return; // a newer request replaced this one; it will update the UI itself
            }

            foreach (PipelineStepViewModel step in Steps)
            {
                step.Apply(report); // converts thumbnails to bitmaps (copies)
            }
            Preview = report.FullResolution is { } full ? MatBitmapConverter.ToBitmap(full) : null;
            StatusText = $"Done: {report.Stats.Computed} computed, {report.Stats.Reused} reused.";
            // Leaving the "using" disposes the report: everything needed was copied into bitmaps.
        }
        catch (Exception ex)
        {
            StatusText = $"Error: {ex.Message}";
        }
    }
}
