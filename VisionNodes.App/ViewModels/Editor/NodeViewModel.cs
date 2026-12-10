using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using Avalonia;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VisionNodes.App.Imaging;
using VisionNodes.App.Services;
using VisionNodes.App.ViewModels.Parameters;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Groups;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.IO;
using VisionNodes.Core.Nodes.Scripting;
using VisionNodes.Core.Nodes.Utility;
using VisionNodes.Core.Registry;
using VisionNodes.Core.Scripting;
// Both Avalonia and OpenCvSharp define "Point". Importing the whole OpenCvSharp namespace would make
// every "Point" ambiguous (error CS0104), so only the one OpenCV type used here is imported, as an alias.
using Mat = OpenCvSharp.Mat;

namespace VisionNodes.App.ViewModels.Editor;

/// <summary>
/// A node on the canvas: a wrapper around a Core <see cref="Node"/> that adds what only the UI
/// needs (position, selection, connectors, thumbnail, status, parameter editors).
/// </summary>
/// <remarks>
/// This is the split promised in Core: Node is UI-free, the ViewModel holds UI state.
/// SmartExchanger mixed both into BaseNodeViewModel. Nothing here depends on Nodify, so the
/// canvas library can be replaced (e.g. by an own canvas) without touching this class.
/// </remarks>
public partial class NodeViewModel : CanvasItemViewModel, IDisposable
{
    /// <param name="exportCommand">
    /// The editor's "export image" command. A node's template cannot reach the editor's DataContext
    /// easily, so the command is handed to every node and the template binds to <see cref="ExportCommand"/>
    /// with the node itself as the parameter.
    /// </param>
    /// <param name="compareCommand">The editor's "open comparison window" command (the button on Compare nodes).</param>
    public NodeViewModel(Node node, NodeDescriptor descriptor, Point location, IFileDialogService dialogs,
        Action parameterChanged, ICommand exportCommand, ICommand compareCommand)
    {
        Node = node;
        Descriptor = descriptor;
        ExportCommand = exportCommand;
        CompareCommand = compareCommand;
        Description = descriptor.Description;
        Location = location;
        IsBypassed = node.IsBypassed; // a node restored by undo or loaded from a file may already be bypassed

        // Ports rarely change after the node is created (the Dataset node's class list does it): plain lists are
        // enough, and when the node's port lists are replaced (PortsChanged) the editor rebuilds the whole ViewModel.
        _builtInputs = node.Inputs;
        _builtOutputs = node.Outputs;
        Inputs = node.Inputs.Select(p => new ConnectorViewModel(this, p, isInput: true)).ToList();
        Outputs = node.Outputs.Select(p => new ConnectorViewModel(this, p, isInput: false)).ToList();

        // A group's connection points end with a "+": dropping a wire there adds a port to the group.
        var addPort = new PortDefinition(ConnectorViewModel.AddPortId, "+", PortType.Image);
        if (node is GroupOutputNode)
        {
            Inputs = [.. Inputs, new ConnectorViewModel(this, addPort, isInput: true)];
        }
        else if (node is GroupInputNode)
        {
            Outputs = [.. Outputs, new ConnectorViewModel(this, addPort, isInput: false)];
        }

        // Preview the image output the user chose with the eye, else the first one (a node like "Measure objects" has
        // only Number outputs: nothing to preview).
        RefreshPreviewOutput();

        // A table (Object features) is shown in the preview area instead of an image.
        PortDefinition? tablePort = node.Outputs.FirstOrDefault(p => p.Type == PortType.Table);
        TableOutput = tablePort is null ? null : new OutputRef(node.Id, tablePort.Id);

        // One editor ViewModel per [Param] property, in declaration order. A group's name is a parameter too:
        // when it changes, the header must follow (Title reads it).
        // A Python node's code declares the variables its panel shows: after any change (the code above all) their
        // editors follow - new declarations get new editors.
        Action changed = node switch
        {
            GroupNode => () => { parameterChanged(); OnPropertyChanged(nameof(Title)); },
            PythonNode => () =>
            {
                parameterChanged();
                RefreshCodeVariables();
                OnPropertyChanged(nameof(Title));
                PythonCodeChanged?.Invoke(this); // the code may import something new
            },
            _ => parameterChanged
        };
        // A reroute point's only parameter (what it carries) is fixed by its wire: nothing for the panel.
        Parameters = node is RerouteNode
            ? []
            : descriptor.Parameters.Select(p => ParameterViewModel.Create(node, p, dialogs, changed)).ToList();
    }

    public Node Node { get; }

    /// <summary>The node type (name, category, parameters) - e.g. to open its help page.</summary>
    public NodeDescriptor Descriptor { get; }

    /// <summary>Exports this node's image (used by the "Save image..." button on the Output node).</summary>
    public ICommand ExportCommand { get; }

    /// <summary>Opens the comparison window (the "Open comparison" button on Compare nodes).</summary>
    public ICommand CompareCommand { get; }

    /// <summary>A Compare node: the node shows its "Open comparison" button.</summary>
    public bool IsCompare => Node is VisionNodes.Core.Nodes.Analysis.CompareNode;

    /// <summary>The node type is not reliable yet: its header shows the experimental mark.</summary>
    public bool IsExperimental => Descriptor.IsExperimental;

    /// <summary>A Python node: the node shows how its code is isolated (<see cref="Isolation"/>).</summary>
    public bool IsPython => Node is PythonNode;

    /// <summary>A Dataset node: its menu offers the review of the annotations.</summary>
    public bool IsDataset => Node is DatasetNode;

    /// <summary>A Camera node: its menu offers recording the camera into a video.</summary>
    public bool IsCamera => Node is CameraNode;

    /// <summary>
    /// Python nodes only: the isolation their code runs in - set by the editor when the node is created and whenever
    /// Python's setup changes (one value for all Python nodes: the setup is app-wide). Null for other nodes.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsolationFull), nameof(IsolationPartial), nameof(IsolationNone))]
    public partial PythonIsolation? Isolation { get; set; }

    // Plain bools for the badge's style classes (as for Status). NotReady has no class: the badge stays grey.
    public bool IsolationFull => Isolation?.Level == PythonIsolationLevel.Full;
    public bool IsolationPartial => Isolation?.Level == PythonIsolationLevel.Partial;
    public bool IsolationNone => Isolation?.Level == PythonIsolationLevel.None;

    // ---- Python: packages the code imports that the interpreter does not have ----

    /// <summary>Python nodes: called after any of its parameters changed - set by the editor (it checks the imports).</summary>
    public Action<NodeViewModel>? PythonCodeChanged { get; set; }

    /// <summary>Python nodes: what "Install..." does - set by the editor (opens Tools > Python nodes with the packages).</summary>
    public Action<NodeViewModel>? InstallPackages { get; set; }

    /// <summary>
    /// Python nodes: the modules the code imports that the chosen interpreter cannot find (top-level names, "skimage"),
    /// found BEFORE the code runs - see PythonImports and PythonRuntime.FindMissingModulesAsync. Empty: nothing missing,
    /// or nothing known (no interpreter yet).
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMissingPackages), nameof(PackagesToInstall), nameof(MissingPackagesText),
        nameof(MissingPackagesToolTip))]
    public partial IReadOnlyList<string> MissingModules { get; set; } = [];

    /// <summary>
    /// Python nodes: the module the last run stopped on ("No module named 'dateutil'"), or null. Kept apart from
    /// <see cref="MissingModules"/>: that one is replaced by every check of the imports, which may finish after the run.
    /// Reading the code cannot see it when a package the code uses needs it (pandas -> dateutil).
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMissingPackages), nameof(PackagesToInstall), nameof(MissingPackagesText),
        nameof(MissingPackagesToolTip))]
    public partial string? FailedImport { get; set; }

    // Both sources together, each module once.
    private IReadOnlyList<string> AllMissing => FailedImport is { } failed && !MissingModules.Contains(failed)
        ? [.. MissingModules, failed]
        : MissingModules;

    public bool HasMissingPackages => AllMissing.Count > 0;

    /// <summary>The pip packages of the missing modules, space-separated ("scikit-image python-dateutil").</summary>
    public string PackagesToInstall => string.Join(" ", AllMissing.Select(PythonImports.PackageOf).Distinct());

    /// <summary>"Not installed: scikit-image" - on the node and in the code editor.</summary>
    public string MissingPackagesText => HasMissingPackages ? $"Not installed: {PackagesToInstall.Replace(" ", ", ")}" : "";

    public string MissingPackagesToolTip
    {
        get
        {
            if (!HasMissingPackages)
            {
                return "";
            }
            var why = new List<string>();
            if (MissingModules.Count > 0)
            {
                why.Add($"The code imports {string.Join(", ", MissingModules)}, which the interpreter of Python nodes does not have.");
            }
            if (FailedImport is { } failed && !MissingModules.Contains(failed))
            {
                why.Add($"The last run stopped with \"No module named '{failed}'\" - also the case when a package the code uses needs it.");
            }
            why.Add("Install... opens Tools > Python nodes with the packages filled in; pip runs only after you confirm its command.");
            return string.Join("\n", why);
        }
    }

    [RelayCommand]
    private void InstallMissingPackages() => InstallPackages?.Invoke(this);

    /// <summary>The header text: the node type's name, or a group's own name.</summary>
    public string Title => Node switch
    {
        GroupNode group => group.Name,
        PythonNode { Title.Length: > 0 } python => python.Title, // the user's name for it ("Watershed")
        _ => Descriptor.DisplayName
    };

    /// <summary>The node has a name of its own (F2, "Rename..."): groups and Python nodes.</summary>
    public bool CanRename => Node is GroupNode or PythonNode;

    /// <summary>The group's name was changed behind the binding's back (rename dialog): let the header follow.</summary>
    public void NotifyTitleChanged() => OnPropertyChanged(nameof(Title));

    /// <summary>A group: double-click opens it.</summary>
    public bool IsGroup => Node is GroupNode;

    /// <summary>"Group input" / "Group output" inside a group: cannot be deleted, copied or bypassed.</summary>
    public bool IsConnectionPoint => Node is GroupInputNode or GroupOutputNode;

    /// <summary>A point on a wire (RerouteViewModel): computes nothing, cannot be bypassed.</summary>
    public bool IsReroute => Node is RerouteNode;

    /// <summary>Created and owned by the editor: the Output node and a group's connection points.</summary>
    public bool IsProtected => IsOutput || IsConnectionPoint;

    public string? Description { get; }

    public IReadOnlyList<ConnectorViewModel> Inputs { get; }

    public IReadOnlyList<ConnectorViewModel> Outputs { get; }

    /// <summary>The panel's parameters. A group's change when the user shows / hides inner parameters on it.</summary>
    public IReadOnlyList<ParameterViewModel> Parameters
    {
        get;
        private set
        {
            field = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasParameters));
        }
    }

    public bool HasParameters => Parameters.Count > 0;

    /// <summary>
    /// For a group: its own parameters (the name) followed by the inner parameters shown on it. Built by the
    /// editor, which knows the registry and the inner nodes.
    /// </summary>
    public void AppendParameters(IEnumerable<ParameterViewModel> parameters) =>
        Parameters = Parameters.Where(p => p.ExposedOn is null).Concat(parameters).ToList();

    /// <summary>
    /// The node's own image output its thumbnail and the big preview show: the one chosen with the eye
    /// (<see cref="Node.PreviewOutputId"/>), otherwise the first. Null for nodes without one, like Output.
    /// </summary>
    public OutputRef? PreviewOutput { get; private set; }

    /// <summary>The editor's reaction to an eye being clicked (one undo step, a new preview) - set by the editor.</summary>
    public Action<NodeViewModel, string>? PreviewChosen { get; set; }

    // Number and Table outputs have no picture: only the other outputs can be previewed.
    private static bool IsImageOutput(PortDefinition port) => port.Type is not (PortType.Number or PortType.Table);

    /// <summary>
    /// Reads <see cref="Node.PreviewOutputId"/> again: what <see cref="PreviewOutput"/> is, and which output's eye is on.
    /// An id that names no image output any more falls back to the first one.
    /// </summary>
    public void RefreshPreviewOutput()
    {
        List<PortDefinition> images = Node.Outputs.Where(IsImageOutput).ToList();
        PortDefinition? shown = images.FirstOrDefault(p => p.Id == Node.PreviewOutputId) ?? images.FirstOrDefault();
        PreviewOutput = shown is null ? null : new OutputRef(Node.Id, shown.Id);
        // The eyes only where there is a choice: a node with one picture needs none (most nodes - less clutter).
        bool choice = images.Count > 1;
        foreach (ConnectorViewModel output in Outputs)
        {
            output.HasPreviewColumn = choice;
            output.CanBePreviewed = choice && !output.IsAddPort && IsImageOutput(output.Port);
            output.IsPreviewed = output.CanBePreviewed && output.Port.Id == shown?.Id;
        }
    }

    /// <summary>The node's Table output, if it has one.</summary>
    public OutputRef? TableOutput { get; }

    /// <summary>The special, undeletable pipeline result node.</summary>
    public bool IsOutput => Node is OutputNode;

    /// <summary>Nodes are drawn above frames (FrameViewModel uses 0).</summary>
    public override int ZIndex => 1;

    // [ObservableProperty] on a PARTIAL property: the CommunityToolkit source generator writes
    // the other half of the property (backing field + setter raising PropertyChanged).
    [ObservableProperty]
    public partial Bitmap? Thumbnail { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSucceeded), nameof(IsFailed), nameof(IsSkipped), nameof(IsBypassStatus))]
    public partial NodeStatus? Status { get; set; }

    /// <summary>
    /// Switched off by the user (a copy of Node.IsBypassed, which the editor changes through the graph): the
    /// node is drawn faded. Separate from <see cref="Status"/>, which arrives only after the next evaluation.
    /// </summary>
    [ObservableProperty]
    public partial bool IsBypassed { get; set; }

    [ObservableProperty]
    public partial string? Message { get; set; }

    /// <summary>Number outputs, e.g. "Threshold = 117", one per line.</summary>
    [ObservableProperty]
    public partial string? Values { get; set; }

    /// <summary>"12 ms": how long the node took when it was last computed; null when it did not run.</summary>
    [ObservableProperty]
    public partial string? DurationText { get; set; }

    /// <summary>Slow enough to deserve attention (shown highlighted): 100 ms and more.</summary>
    [ObservableProperty]
    public partial bool IsSlow { get; set; }

    // Plain bools for the view: XAML can switch style classes on bools without a converter.
    public bool IsSucceeded => Status == NodeStatus.Succeeded;
    public bool IsFailed => Status == NodeStatus.Failed;
    public bool IsSkipped => Status == NodeStatus.Skipped;
    public bool IsBypassStatus => Status == NodeStatus.Bypassed;

    private void RefreshCodeVariables()
    {
        foreach (CodeVariablesParameterViewModel variables in Parameters.OfType<CodeVariablesParameterViewModel>())
        {
            variables.Refresh();
        }
    }

    /// <summary>Refreshes all parameter editors after the node was changed from code.</summary>
    public void ReloadParameters()
    {
        foreach (ParameterViewModel parameter in Parameters)
        {
            parameter.Reload();
        }
    }

    /// <summary>Takes the outcome, numbers and thumbnail of this node from a fresh report (UI thread).</summary>
    /// <param name="previewSource">
    /// Whose image to show as the thumbnail. Usually <see cref="PreviewOutput"/>; for the Output node
    /// the editor passes the output wired INTO it (it has no image of its own).
    /// </param>
    /// <param name="thumbnail">False: keep the current thumbnail (live camera frames update it only a few times a second).</param>
    // The node's port lists this ViewModel was built from. A node never changes a list in place - it makes a new one
    // (copy-on-write, see Node) - so "another list" is exactly "the ports changed".
    private readonly IReadOnlyList<PortDefinition> _builtInputs, _builtOutputs;

    /// <summary>The node's ports are not the ones its connectors show any more (a parameter rebuilt them).</summary>
    public bool PortsChanged => !ReferenceEquals(Node.Inputs, _builtInputs) || !ReferenceEquals(Node.Outputs, _builtOutputs);

    public void Apply(EvaluationReport report, OutputRef? previewSource, bool thumbnail = true)
    {
        NodeOutcome? outcome = report.GetOutcome(Node.Id);
        Status = outcome?.Status;
        Message = outcome?.Message;
        if (IsPython)
        {
            // "No module named 'x'" - also for a module the code does not import itself (a package it uses needs it):
            // the Install line shows it too. A successful run clears it.
            FailedImport = Status == NodeStatus.Failed ? PythonImports.MissingModuleIn(Message) : null;
        }

        IEnumerable<string> numbers = Node.Outputs
            .Where(port => port.Type == PortType.Number)
            .Select(port => (port.DisplayName, Value: report.GetNumber(Node.Id, port.Id)))
            .Where(item => item.Value is not null)
            .Select(item => $"{item.DisplayName} = {FormatNumber(item.Value!.Value)}");
        string joined = string.Join(Environment.NewLine, numbers);
        Values = joined.Length > 0 ? joined : null;

        if (thumbnail)
        {
            Mat? image = previewSource is { } source ? report.GetThumbnail(source.NodeId, source.PortId) : null;
            Thumbnail = image is null ? null : MatBitmapConverter.ToBitmap(image);
        }

        TimeSpan? duration = report.GetDuration(Node.Id);
        // A bypassed node did not compute: its corner says so instead of showing a time.
        DurationText = Status == NodeStatus.Bypassed ? "bypassed" : duration is { } d ? FormatDuration(d) : null;
        IsSlow = duration?.TotalMilliseconds >= 100;
    }

    /// <summary>"&lt;1 ms", "12 ms", "1.4 s" - precise enough to compare nodes, not more.</summary>
    public static string FormatDuration(TimeSpan duration) => duration.TotalMilliseconds switch
    {
        < 1 => "<1 ms",
        < 1000 => $"{duration.TotalMilliseconds:0} ms",
        _ => $"{duration.TotalSeconds:0.0} s"
    };

    /// <summary>
    /// Whole numbers with thousands separators ("233 456"), others with at most 2 decimals ("40,17").
    /// Both use the current culture, so a Polish system shows a decimal comma and space separators.
    /// </summary>
    private static string FormatNumber(double value) =>
        value == Math.Floor(value) && Math.Abs(value) < 1e15 ? value.ToString("N0") : value.ToString("0.##");

    /// <summary>
    /// Undo / redo rebuilt the canvas: until the next evaluation arrives, this node shows what the previous ViewModel
    /// of the same node showed (thumbnail, status, numbers, time) instead of an empty box. The bitmap is MOVED, not
    /// copied: the previous ViewModel gives it up, so disposing that one does not free it.
    /// </summary>
    public void TakeDisplayFrom(NodeViewModel previous)
    {
        Bitmap? thumbnail = previous.Thumbnail;
        previous._handingOver = true;
        try
        {
            previous.Thumbnail = null; // not disposed: handed over (OnThumbnailChanged)
        }
        finally
        {
            previous._handingOver = false;
        }
        Thumbnail = thumbnail;
        Status = previous.Status;
        Message = previous.Message;
        Values = previous.Values;
        DurationText = previous.DurationText;
        IsSlow = previous.IsSlow;
    }

    // True only inside TakeDisplayFrom: the thumbnail is leaving to another ViewModel, not being thrown away.
    private bool _handingOver;

    // An Avalonia Bitmap holds native (Skia) memory: dispose the replaced one - unless it was handed over.
    partial void OnThumbnailChanged(Bitmap? oldValue, Bitmap? newValue)
    {
        if (!_handingOver)
        {
            oldValue?.Dispose();
        }
    }

    public void Dispose() => Thumbnail = null; // goes through OnThumbnailChanged
}
