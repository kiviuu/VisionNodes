using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VisionNodes.App.Services;
using VisionNodes.Core.Nodes.IO;
using VisionNodes.Core.Scripting;
using VisionNodes.Core.Training;

namespace VisionNodes.App.ViewModels;

/// <summary>
/// A choice in a drop-down: its text (the enum value's [Description]) and value. Not generic: compiled XAML bindings
/// (x:DataType) cannot name a generic type.
/// </summary>
public sealed record TrainingChoice(string Label, Enum Value)
{
    public static IReadOnlyList<TrainingChoice> All<T>() where T : struct, Enum =>
        Enum.GetValues<T>().Select(v => new TrainingChoice(
            typeof(T).GetField(v.ToString())?.GetCustomAttribute<DescriptionAttribute>()?.Description ?? v.ToString(), v)).ToList();
}

/// <summary>One finished epoch in the table: the validation numbers that say how good the model is now.</summary>
/// <param name="MaskMap50">Segmentation: how well the outlines (not only the boxes) fit; "-" for detection.</param>
public sealed record TrainingEpochRow(int Epoch, string Map50, string Map5095, string MaskMap50, string Precision, string Recall,
    string BoxLoss);

/// <summary>
/// The training window: a YOLO model trained on a Dataset node's data set with Ultralytics (in the user's Python),
/// exported as ONNX, then put into a YOLO detector node.
/// </summary>
/// <remarks>
/// Not modal - training takes from minutes to hours and the editor stays usable. Closing the window stops the
/// training (the view calls <see cref="Stop"/>): a Python process running on with nothing showing it would be
/// invisible work the user cannot end.
/// </remarks>
public sealed partial class TrainingViewModel : ViewModelBase
{
    private const int MaxLogLines = 300;

    private readonly Guid _datasetId;
    private readonly string _datasetFolder;
    private readonly YoloTask _task;
    private readonly PythonRuntime? _python;
    private readonly string _weightsCache;
    private readonly IFileDialogService _dialogs;
    private readonly Action<string, Guid> _useModel;
    private readonly Action _openPythonSettings;
    private readonly List<string> _log = new();
    private CancellationTokenSource? _checking;
    private bool _logUpdatePending;

    /// <param name="weightsCache">Python's working folder: the pretrained weights Ultralytics downloads stay there.</param>
    /// <param name="useModel">Puts the exported model (path) into a YOLO detector next to the Dataset node (id).</param>
    /// <param name="openPythonSettings">Tools > Python nodes, with "ultralytics" ready in its Install box.</param>
    public TrainingViewModel(DatasetNode dataset, PythonRuntime? python, string weightsCache, IFileDialogService dialogs,
        Action<string, Guid> useModel, Action openPythonSettings)
    {
        _datasetId = dataset.Id;
        _datasetFolder = dataset.Folder ?? "";
        _task = YoloTraining.TaskOf(dataset);
        TaskText = _task == YoloTask.Segment
            ? "Segmentation (outlines): the Dataset node writes polygons. The model goes into a YOLO segmentation node."
            : "Detection (boxes): the Dataset node writes boxes. The model goes into a YOLO detector node. (Polygons in the Dataset node train a segmentation model.)";
        _python = python;
        _weightsCache = weightsCache;
        _dialogs = dialogs;
        _useModel = useModel;
        _openPythonSettings = openPythonSettings;

        DatasetProblem = YoloTraining.CheckDataset(dataset);
        DatasetText = DatasetProblem is null
            ? $"{_datasetFolder}\n{Count("train")} training and {Count("val")} validation images, classes: {string.Join(", ", dataset.Classes)}"
            : _datasetFolder;
        OutputFolder = _datasetFolder.Length > 0 ? YoloTraining.DefaultOutputFolder(_datasetFolder) : "";
        Size = Sizes[0];
        Device = Devices[0];
        if (_python is not null)
        {
            _python.Changed += OnPythonChanged;
        }
        _ = CheckPythonAsync();
    }

    public string Title => $"Train model - {Path.GetFileName(_datasetFolder.TrimEnd('/', '\\'))}";

    public string DatasetText { get; }

    /// <summary>What the model learns - from the Dataset node's Shapes.</summary>
    public string TaskText { get; }

    /// <summary>Why this data set cannot be trained on (null: it can).</summary>
    public string? DatasetProblem { get; }

    public bool HasDatasetProblem => DatasetProblem is not null;

    // ---- Python and Ultralytics ----

    /// <summary>The interpreter, or what is missing.</summary>
    [ObservableProperty]
    public partial string PythonText { get; set; } = "";

    /// <summary>"Ultralytics 8.3.40" / "Checking..." / "Not installed".</summary>
    [ObservableProperty]
    public partial string UltralyticsText { get; set; } = "";

    /// <summary>Shows the "Install..." button: Python is there, Ultralytics is not.</summary>
    [ObservableProperty]
    public partial bool CanInstall { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    public partial bool UltralyticsReady { get; set; }

    private PythonInterpreter? Interpreter => _python?.Interpreter;

    private void OnPythonChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() => _ = CheckPythonAsync());

    /// <summary>Is there a Python, and does it have Ultralytics? (Importing it takes seconds: PyTorch.)</summary>
    [RelayCommand]
    private async Task CheckPythonAsync()
    {
        _checking?.Cancel();
        _checking = new CancellationTokenSource();
        CancellationToken token = _checking.Token;
        UltralyticsReady = false;
        CanInstall = false;
        if (Interpreter is not { } interpreter)
        {
            PythonText = _python?.InterpreterError is { } error
                ? $"Python: {error}"
                : "No Python chosen: choose your interpreter in Tools > Python nodes.";
            UltralyticsText = "";
            return;
        }
        PythonText = $"Python {interpreter.Version}: {interpreter.Path}";
        UltralyticsText = "Checking Ultralytics...";
        try
        {
            string? version = await Task.Run(() => YoloTraining.UltralyticsVersionAsync(interpreter, token), token);
            if (token.IsCancellationRequested)
            {
                return;
            }
            UltralyticsReady = version is not null;
            CanInstall = version is null;
            UltralyticsText = version is not null
                ? $"Ultralytics {version}"
                : "Ultralytics is not installed in this Python. Install it (it brings PyTorch - a few GB): pip install ultralytics";
        }
        catch (OperationCanceledException)
        {
            // A newer check replaced this one.
        }
        catch (InvalidOperationException ex)
        {
            UltralyticsText = ex.Message;
        }
    }

    /// <summary>Tools > Python nodes with "ultralytics" in its Install box (pip runs after the user confirms).</summary>
    [RelayCommand]
    private void InstallUltralytics() => _openPythonSettings();

    // ---- settings ----

    public IReadOnlyList<TrainingChoice> Sizes { get; } = TrainingChoice.All<YoloModelSize>();

    public IReadOnlyList<TrainingChoice> Devices { get; } = TrainingChoice.All<TrainingDevice>();

    [ObservableProperty]
    public partial TrainingChoice? Size { get; set; }

    [ObservableProperty]
    public partial TrainingChoice? Device { get; set; }

    [ObservableProperty]
    public partial decimal Epochs { get; set; } = 50;

    [ObservableProperty]
    public partial decimal ImageSize { get; set; } = 640;

    [ObservableProperty]
    public partial decimal Batch { get; set; } = 16;

    [ObservableProperty]
    public partial decimal Patience { get; set; } = 20;

    [ObservableProperty]
    public partial string OutputFolder { get; set; } = "";

    [RelayCommand]
    private async Task BrowseOutputAsync()
    {
        if (await _dialogs.PickFolderAsync() is { } folder)
        {
            OutputFolder = folder;
        }
    }

    // ---- the run ----

    [ObservableProperty]
    public partial double EpochProgress { get; set; }

    [ObservableProperty]
    public partial double EpochTotal { get; set; } = 1;

    [ObservableProperty]
    public partial string ProgressText { get; set; } = "";

    [ObservableProperty]
    public partial string ResultText { get; set; } = "";

    [ObservableProperty]
    public partial string LogText { get; set; } = "";

    public ObservableCollection<TrainingEpochRow> EpochRows { get; } = new();

    /// <summary>The run's folder (weights, plots, results.csv).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRunFolder))]
    public partial string? RunFolder { get; set; }

    public bool HasRunFolder => RunFolder is not null;

    /// <summary>The exported model, ready for the YOLO detector.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UseModelCommand))]
    public partial string? OnnxPath { get; set; }

    /// <summary>Weights of a stopped or failed run that can still be exported.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ExportWeightsCommand))]
    public partial string? LeftWeights { get; set; }

    private bool CanStart() => DatasetProblem is null && UltralyticsReady && !StartCommand.IsRunning && !ExportWeightsCommand.IsRunning;

    [RelayCommand(CanExecute = nameof(CanStart), IncludeCancelCommand = true)]
    private async Task StartAsync(CancellationToken cancellationToken)
    {
        if (Interpreter is not { } interpreter)
        {
            return;
        }
        var options = new YoloTrainingOptions
        {
            DatasetFolder = _datasetFolder,
            OutputFolder = string.IsNullOrWhiteSpace(OutputFolder) ? YoloTraining.DefaultOutputFolder(_datasetFolder) : OutputFolder,
            Task = _task,
            Size = Size?.Value is YoloModelSize size ? size : YoloModelSize.Nano,
            Device = Device?.Value is TrainingDevice device ? device : TrainingDevice.Automatic,
            Epochs = (int)Epochs,
            ImageSize = (int)ImageSize,
            Batch = (int)Batch,
            Patience = (int)Patience
        };
        EpochRows.Clear();
        OnnxPath = null;
        LeftWeights = null;
        RunFolder = null;
        EpochProgress = 0;
        EpochTotal = options.Epochs;
        ResultText = "";
        ProgressText = $"Starting: {options.BaseModel} (downloaded on first use), {options.Epochs} epochs...";
        AddLog($"--- Training {options.BaseModel} on {options.DatasetFolder} ---");

        // Created HERE, on the UI thread: Progress<T> sends every event back to the thread it was created on.
        var progress = new Progress<TrainingEvent>(OnEvent);
        TrainingResult result = await Task.Run(() => YoloTraining.TrainAsync(interpreter, options, _weightsCache, progress,
            cancellationToken), CancellationToken.None);
        ShowResult(result);
    }

    /// <summary>The best weights of a stopped run as ONNX: what was learned so far is not lost.</summary>
    [RelayCommand(CanExecute = nameof(CanExportWeights))]
    private async Task ExportWeightsAsync()
    {
        if (Interpreter is not { } interpreter || LeftWeights is not { } weights)
        {
            return;
        }
        ProgressText = "Exporting the weights as ONNX...";
        var progress = new Progress<TrainingEvent>(OnEvent); // on the UI thread, see StartAsync
        TrainingResult result = await Task.Run(() => YoloTraining.ExportAsync(interpreter, weights, (int)ImageSize, _weightsCache,
            progress, CancellationToken.None));
        ShowResult(result with { RunFolder = RunFolder });
    }

    private bool CanExportWeights() => LeftWeights is not null && !StartCommand.IsRunning;

    [RelayCommand(CanExecute = nameof(CanUseModel))]
    private void UseModel()
    {
        if (OnnxPath is { } path)
        {
            _useModel(path, _datasetId);
            ResultText = $"The model is in the {(_task == YoloTask.Segment ? "YOLO segmentation" : "YOLO detector")} node (Ctrl+Z undoes it).";
        }
    }

    private bool CanUseModel() => OnnxPath is not null;

    /// <summary>Closing the window: a running training stops (Python and its workers end).</summary>
    public void Stop()
    {
        if (StartCommand.IsRunning)
        {
            StartCommand.Cancel();
        }
        _checking?.Cancel();
        if (_python is not null)
        {
            _python.Changed -= OnPythonChanged;
        }
    }

    private void OnEvent(TrainingEvent e)
    {
        switch (e)
        {
            case TrainingLog log:
                AddLog(log.Line);
                break;
            case TrainingVersion version:
                AddLog($"Ultralytics {version.Version}");
                break;
            case TrainingStarted started:
                RunFolder = started.RunFolder;
                EpochTotal = Math.Max(1, started.Epochs);
                ProgressText = $"Training on {started.Device}...";
                break;
            case TrainingBatch batch:
                EpochTotal = Math.Max(1, batch.Epochs);
                EpochProgress = batch.Epoch - 1 + (double)batch.Batch / Math.Max(1, batch.Batches);
                ProgressText = $"Epoch {batch.Epoch} / {batch.Epochs} - batch {batch.Batch} / {batch.Batches}";
                break;
            case TrainingEpoch epoch:
                EpochProgress = epoch.Epoch;
                EpochRows.Insert(0, Row(epoch)); // the newest on top
                ProgressText = $"Epoch {epoch.Epoch} / {epoch.Epochs} done";
                break;
            case TrainingExported exported:
                AddLog($"Exported: {exported.OnnxPath}");
                break;
        }
    }

    private void ShowResult(TrainingResult result)
    {
        RunFolder = result.RunFolder ?? RunFolder;
        switch (result.Outcome)
        {
            case TrainingOutcome.Succeeded:
                OnnxPath = result.OnnxPath;
                LeftWeights = null;
                ProgressText = "Done.";
                ResultText = $"The model is ready: {result.OnnxPath}. Use in graph puts it into the graph.";
                break;
            case TrainingOutcome.Cancelled:
                LeftWeights = result.Weights;
                ProgressText = "Stopped.";
                ResultText = result.Weights is null
                    ? "Stopped before the first epoch ended: nothing was saved."
                    : "Stopped. The best weights so far are saved - Export them to use the model as it is now.";
                break;
            default:
                LeftWeights = result.Weights;
                ProgressText = "Failed.";
                ResultText = $"Training failed: {result.Error}";
                break;
        }
        ExportWeightsCommand.NotifyCanExecuteChanged();
        StartCommand.NotifyCanExecuteChanged();
    }

    private static TrainingEpochRow Row(TrainingEpoch epoch)
    {
        string Value(string key) => epoch.Metrics.TryGetValue(key, out double v) ? v.ToString("0.000", CultureInfo.InvariantCulture) : "-";
        return new TrainingEpochRow(epoch.Epoch, Value("metrics/mAP50(B)"), Value("metrics/mAP50-95(B)"), Value("metrics/mAP50(M)"),
            Value("metrics/precision(B)"), Value("metrics/recall(B)"), Value("train/box_loss"));
    }

    /// <summary>
    /// A line for the log. A progress bar redraws itself many times a second (one line each): a new state of the same
    /// bar replaces the previous one. The text box is rebuilt at most once per dispatcher turn.
    /// </summary>
    private void AddLog(string line)
    {
        if (_log.Count > 0 && IsProgressBar(line) && IsProgressBar(_log[^1]) && SameBar(line, _log[^1]))
        {
            _log[^1] = line;
        }
        else
        {
            _log.Add(line);
            if (_log.Count > MaxLogLines)
            {
                _log.RemoveRange(0, _log.Count - MaxLogLines);
            }
        }
        if (!_logUpdatePending)
        {
            _logUpdatePending = true;
            Dispatcher.UIThread.Post(() =>
            {
                _logUpdatePending = false;
                LogText = string.Join(Environment.NewLine, _log);
            }, DispatcherPriority.Background);
        }

        static bool IsProgressBar(string text) => text.Contains("%|", StringComparison.Ordinal) || text.Contains("it/s]", StringComparison.Ordinal);
        static bool SameBar(string a, string b) => a.Length >= 12 && b.Length >= 12 && a.AsSpan(0, 12).SequenceEqual(b.AsSpan(0, 12));
    }

    private int Count(string split)
    {
        string folder = Path.Combine(_datasetFolder, "images", split);
        return Directory.Exists(folder) ? Directory.EnumerateFiles(folder).Count() : 0;
    }
}
