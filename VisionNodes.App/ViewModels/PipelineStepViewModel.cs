using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using OpenCvSharp;
using VisionNodes.App.Imaging;
using VisionNodes.App.Services;
using VisionNodes.App.ViewModels.Parameters;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;
using VisionNodes.Core.Registry;

namespace VisionNodes.App.ViewModels;

/// <summary>
/// One step of the pipeline as shown in the list: a wrapper around a Core <see cref="Node"/>
/// that adds what only the UI needs (title, thumbnail, status for colouring).
/// </summary>
/// <remarks>
/// This is the split promised in Core: Node is UI-free, the ViewModel holds UI state.
/// SmartExchanger mixed both into BaseNodeViewModel.
/// </remarks>
public partial class PipelineStepViewModel : ViewModelBase, IDisposable
{
    /// <param name="parameterChanged">Called after the user edits any parameter (MainViewModel re-evaluates).</param>
    public PipelineStepViewModel(Node node, NodeDescriptor descriptor, IFileDialogService dialogs, Action parameterChanged)
    {
        Node = node;
        Title = descriptor.DisplayName;
        Description = descriptor.Description;
        // The first output is the one we preview (all current nodes have exactly one).
        PreviewOutput = node.Outputs.Count > 0 ? new OutputRef(node.Id, node.Outputs[0].Id) : null;

        // One editor ViewModel per [Param] property, in declaration order. Built once: the set of
        // parameters of a node never changes, only their values do.
        Parameters = descriptor.Parameters
            .Select(p => ParameterViewModel.Create(node, p, dialogs, parameterChanged))
            .ToList();
    }

    public Node Node { get; }

    public string Title { get; }

    public string? Description { get; }

    public IReadOnlyList<ParameterViewModel> Parameters { get; }

    public bool HasParameters => Parameters.Count > 0;

    /// <summary>Refreshes all editors after the node was changed from code.</summary>
    public void ReloadParameters()
    {
        foreach (ParameterViewModel parameter in Parameters)
        {
            parameter.Reload();
        }
    }

    public OutputRef? PreviewOutput { get; }

    // [ObservableProperty] on a PARTIAL property: the CommunityToolkit source generator writes
    // the other half of the property (backing field + setter raising PropertyChanged), which is
    // what bindings listen to. Without PropertyChanged, the UI would never notice a new value.
    [ObservableProperty]
    public partial Bitmap? Thumbnail { get; set; }

    // NotifyPropertyChangedFor: when Status changes, also tell the UI that IsSucceeded/... changed,
    // because those are computed from Status and have no setter of their own.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSucceeded), nameof(IsFailed), nameof(IsSkipped))]
    public partial NodeStatus? Status { get; set; }

    [ObservableProperty]
    public partial string? Message { get; set; }

    /// <summary>Number outputs of the step, e.g. "Threshold = 117" for Otsu.</summary>
    [ObservableProperty]
    public partial string? Values { get; set; }

    // Plain bools for the view: XAML can switch style classes on bools without a converter.
    public bool IsSucceeded => Status == NodeStatus.Succeeded;
    public bool IsFailed => Status == NodeStatus.Failed;
    public bool IsSkipped => Status == NodeStatus.Skipped;

    /// <summary>Takes the outcome and thumbnail of this step from a fresh report (UI thread).</summary>
    public void Apply(EvaluationReport report)
    {
        NodeOutcome? outcome = report.GetOutcome(Node.Id);
        Status = outcome?.Status;
        Message = outcome?.Message;

        IEnumerable<string> numbers = Node.Outputs
            .Where(port => port.Type == PortType.Number)
            .Select(port => (port.DisplayName, Value: report.GetNumber(Node.Id, port.Id)))
            .Where(item => item.Value is not null)
            .Select(item => $"{item.DisplayName} = {FormatNumber(item.Value!.Value)}");
        // One value per line: the column is narrow, and a long single line would be cut off.
        string joined = string.Join(Environment.NewLine, numbers);
        Values = joined.Length > 0 ? joined : null;

        Mat? thumbnail = PreviewOutput is { } output ? report.GetThumbnail(output.NodeId, output.PortId) : null;
        Thumbnail = thumbnail is null ? null : MatBitmapConverter.ToBitmap(thumbnail);
    }

    /// <summary>
    /// Whole numbers with thousands separators ("233 456"), others with at most 2 decimals ("40,17").
    /// The previous "G4" format switched to scientific notation above 9999 ("2,335E+05").
    /// Both use the current culture, so a Polish system shows a decimal comma and space separators.
    /// </summary>
    private static string FormatNumber(double value) =>
        value == Math.Floor(value) && Math.Abs(value) < 1e15 ? value.ToString("N0") : value.ToString("0.##");

    // Generated hook: called by the generated setter after the value changed.
    // An Avalonia Bitmap holds native (Skia) memory, so the replaced one must be disposed,
    // exactly like a Mat. The Image control already shows the new one at this point.
    partial void OnThumbnailChanged(Bitmap? oldValue, Bitmap? newValue) => oldValue?.Dispose();

    public void Dispose() => Thumbnail = null; // goes through OnThumbnailChanged
}
