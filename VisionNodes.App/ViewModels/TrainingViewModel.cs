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
/// <param name="Epoch">The epoch's number, or "best": the final validation of the best weights.</param>
/// <param name="Values">One per <see cref="TrainingViewModel.Columns"/> entry; "-" when the epoch did not report it.</param>
public sealed record TrainingEpochRow(string Epoch, IReadOnlyList<string> Values);

/// <summary>A column of the epoch table: its header, what it means and the Ultralytics metric it shows.</summary>
public sealed record TrainingColumn(string Header, string Tip, string Metric);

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
        TaskText = _task switch
        {
            YoloTask.Segment => "Segmentation (outlines): the Dataset node writes polygons. The model goes into a YOLO segmentation node.",
            YoloTask.Classify => "Classification (one class per picture): the Dataset node sorts the pictures into class folders. " +
                                 "The model goes into a YOLO classifier node.",
            _ => "Detection (boxes): the Dataset node writes boxes. The model goes into a YOLO detector node. " +
                 "(Polygons in the Dataset node train a segmentation model, the Classification format a classifier.)"
        };
        Columns = ColumnsFor(_task);
        ImageSize = YoloTrainingOptions.DefaultImageSize(_task);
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
        Optimizer = Optimizers[0];
        if (_python is not null)
        {
            _python.Changed += OnPythonChanged;
        }
        _ = CheckPythonAsync();
    }

    public string Title => $"Train model - {Path.GetFileName(_datasetFolder.TrimEnd('/', '\\'))}";

    public string DatasetText { get; }

    /// <summary>What the model learns - from the Dataset node's Format and Shapes.</summary>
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
        CanFix = false;
        CanInstallCuda = false;
        TorchCardIdle = false;
        TorchText = "";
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
            // The card is asked once per window (nvidia-smi), at the same time as Python.
            _gpu ??= Task.Run(() => GraphicsCard.DetectNvidiaAsync(CancellationToken.None));
            UltralyticsCheck check = await Task.Run(() => YoloTraining.CheckUltralyticsAsync(interpreter, token), token);
            NvidiaGpu? gpu = await _gpu;
            if (token.IsCancellationRequested)
            {
                return;
            }
            UltralyticsReady = check.Ready;
            bool missing = check.Version is null && check.ImportError?.StartsWith("ModuleNotFoundError", StringComparison.Ordinal) != false;
            // Not installed -> Install; installed but not loading -> Fix (pip --upgrade of the packages that fail).
            _fixPackages = missing ? [] : check.Version is null ? ["ultralytics"] : check.Broken.Select(b => b.Package).ToList();
            CanInstall = missing;
            CanFix = _fixPackages.Count > 0;
            UltralyticsText = YoloTraining.Advice(check, interpreter) ?? $"Ultralytics {check.Version}";
            if (check.Torch is { } torch)
            {
                TorchText = GraphicsCard.Describe(torch, gpu, out _cudaBuild);
                CanInstallCuda = _cudaBuild is not null;
                TorchCardIdle = gpu is not null && !torch.CudaAvailable;
            }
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

    /// <summary>Shows the "Fix" button: installed packages do not load (named in UltralyticsText).</summary>
    [ObservableProperty]
    public partial bool CanFix { get; set; }

    /// <summary>What PyTorch trains on ("PyTorch 2.5.1+cpu is the build for the processor only: ..."); "" before the check.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTorchText))]
    public partial string TorchText { get; set; } = "";

    public bool HasTorchText => TorchText.Length > 0;

    /// <summary>There is an NVIDIA card, but PyTorch cannot use it: the line is shown as a warning.</summary>
    [ObservableProperty]
    public partial bool TorchCardIdle { get; set; }

    /// <summary>Shows "Install PyTorch for NVIDIA": an NVIDIA card sits idle, and a CUDA build fits its driver.</summary>
    [ObservableProperty]
    public partial bool CanInstallCuda { get; set; }

    /// <summary>pip is running (Install, Fix or PyTorch for NVIDIA): its output goes to the log.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    public partial bool IsInstalling { get; set; }

    /// <summary>Asks yes / no (title, message, confirm button) over the window - set by the window service.</summary>
    public Func<string, string, string, Task<bool>>? Confirm { get; set; }

    private IReadOnlyList<string> _fixPackages = [];
    private string? _cudaBuild;
    private Task<NvidiaGpu?>? _gpu;
    private CancellationTokenSource? _installing;

    /// <summary>
    /// Installs Ultralytics into the interpreter (after the user confirmed the pip command). A Python the system
    /// manages (PEP 668) refuses pip: then Tools > Python nodes, which shows how to make a venv.
    /// </summary>
    [RelayCommand]
    private Task InstallUltralyticsAsync() => RunPackagesAsync(["ultralytics"], upgrade: false);

    /// <summary>Updates the packages that do not load (e.g. matplotlib built for NumPy 1.x) - after a confirmation.</summary>
    [RelayCommand]
    private Task FixPackagesAsync() => RunPackagesAsync(_fixPackages, upgrade: true);

    private Task RunPackagesAsync(IReadOnlyList<string> packages, bool upgrade)
    {
        if (Interpreter is not { } python || packages.Count == 0)
        {
            return Task.CompletedTask;
        }
        string command = PythonPackages.Command(python, packages, ignoreInstalled: false, upgrade);
        return RunPipAsync(upgrade ? "Update Python packages" : "Install Python packages", upgrade ? "Update" : "Install",
            $"pip will download {string.Join(", ", packages)} from the internet (PyPI) and " +
            (upgrade ? "replace the installed version by the newest one." : "install it."),
            [command], $"Installing {string.Join(", ", packages)}",
            (output, token) => PythonPackages.InstallAsync(python, packages, ignoreInstalled: false, output, token, upgrade));
    }

    /// <summary>
    /// Replaces the processor-only PyTorch by its CUDA build for the NVIDIA card - two fixed pip steps (uninstall, then
    /// install from PyTorch's own index), after the user confirmed both commands.
    /// </summary>
    [RelayCommand]
    private Task InstallPyTorchForNvidiaAsync()
    {
        if (Interpreter is not { } python || _cudaBuild is not { } build)
        {
            return Task.CompletedTask;
        }
        return RunPipAsync("Install PyTorch for NVIDIA", "Install",
            $"PyTorch (torch, torchvision) is uninstalled and installed again in its build for NVIDIA cards ({build}) from " +
            $"PyTorch's own server ({GraphicsCard.PyTorchIndex}) - about 3 GB. If the download fails, the processor-only " +
            "PyTorch is gone too: Install it again here (Fix or Install) or retry.",
            PythonPackages.PyTorchCudaCommands(python, build), $"Installing PyTorch for NVIDIA ({build})",
            (output, token) => PythonPackages.InstallPyTorchForCudaAsync(python, build, output, token));
    }

    /// <summary>
    /// pip in the interpreter - the same as Install in Tools > Python nodes: only after the user confirmed the exact
    /// commands (it downloads from the internet and runs outside the sandbox), its output in the log, then a new check.
    /// </summary>
    private async Task RunPipAsync(string title, string confirmText, string what, IReadOnlyList<string> commands, string busyText,
        Func<IProgress<string>, CancellationToken, Task<int>> run)
    {
        if (Interpreter is not { } python || IsInstalling || StartCommand.IsRunning || Confirm is null)
        {
            return;
        }
        if (python.ExternallyManaged)
        {
            _openPythonSettings(); // pip refuses here (PEP 668): the settings show how to make a venv
            return;
        }
        string nl = Environment.NewLine;
        bool agreed = await Confirm(title,
            $"{what}{nl}{nl}Into this interpreter:{nl}{python.Path}{nl}{nl}" +
            "Like typing the commands in a terminal: it runs outside the sandbox of Python nodes, and installing a package may run " +
            $"that package's own code.{nl}{nl}{string.Join(nl, commands)}",
            confirmText);
        if (!agreed)
        {
            return;
        }
        AppLog.Info($"Training: {string.Join(" ; ", commands)}");
        IsInstalling = true;
        CanFix = false;
        CanInstall = false;
        CanInstallCuda = false;
        UltralyticsText = $"{busyText}... (pip's output is in the log below)";
        foreach (string command in commands)
        {
            AddLog($"--- {command} ---");
        }
        _installing = new CancellationTokenSource();
        // Created here, on the UI thread: pip's lines arrive on other threads and are posted back.
        var output = new Progress<string>(AddLog);
        try
        {
            int exit = await run(output, _installing.Token);
            AddLog(exit == 0 ? "--- pip: done ---" : $"--- pip stopped with exit code {exit}: see above ---");
        }
        catch (OperationCanceledException)
        {
            AddLog("--- pip was stopped ---");
        }
        catch (InvalidOperationException ex)
        {
            AddLog(ex.Message);
        }
        finally
        {
            _installing.Dispose();
            _installing = null;
            IsInstalling = false;
        }
        // The runtime examines the interpreter again (Python nodes see the new packages too) - slow, so not on the UI
        // thread; its Changed event then runs the check of this window again.
        if (_python is { } runtime)
        {
            await Task.Run(runtime.Recheck);
        }
        else
        {
            await CheckPythonAsync();
        }
    }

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

    // ---- advanced: Ultralytics' defaults until changed ----

    public IReadOnlyList<TrainingChoice> Optimizers { get; } = TrainingChoice.All<TrainingOptimizer>();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSetLearningRate))]
    public partial TrainingChoice? Optimizer { get; set; }

    [ObservableProperty]
    public partial decimal LearningRate { get; set; } = 0.01m;

    /// <summary>Automatic chooses the learning rate too (Ultralytics ignores lr0 then): the box is off.</summary>
    public bool CanSetLearningRate => Optimizer?.Value is TrainingOptimizer o && o != TrainingOptimizer.Automatic;

    [ObservableProperty]
    public partial bool CosineLearningRate { get; set; }

    [ObservableProperty]
    public partial decimal HueShift { get; set; } = 0.015m;

    [ObservableProperty]
    public partial decimal FlipLeftRight { get; set; } = 0.5m;

    /// <summary>
    /// Another optimizer: its usual learning rate replaces the previous one's (0.01 SGD, 0.001 AdamW) - but a value
    /// the user typed stays.
    /// </summary>
    partial void OnOptimizerChanged(TrainingChoice? oldValue, TrainingChoice? newValue)
    {
        if (newValue?.Value is not TrainingOptimizer next || next == TrainingOptimizer.Automatic)
        {
            return;
        }
        var previous = oldValue?.Value as TrainingOptimizer? ?? TrainingOptimizer.Automatic;
        if (LearningRate == (decimal)YoloTrainingOptions.DefaultLearningRate(previous))
        {
            LearningRate = (decimal)YoloTrainingOptions.DefaultLearningRate(next);
        }
    }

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

    /// <summary>The finished epochs of this run, for the hints.</summary>
    private readonly List<TrainingEpoch> _epochs = new();

    /// <summary>"mAP50 0.705, mAP50-95 0.381" of the final validation of the best weights; null before it.</summary>
    private string? _finalScores;

    /// <summary>Under- / overfitting and the like, from the epochs so far (TrainingDiagnosis); "" when nothing to say.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasHints))]
    public partial string HintText { get; set; } = "";

    public bool HasHints => HintText.Length > 0;

    /// <summary>A hint worth acting on is among them: shown in orange.</summary>
    [ObservableProperty]
    public partial bool HintIsWarning { get; set; }

    /// <summary>The epoch table's columns (after "Epoch"): they depend on what the model learns.</summary>
    public IReadOnlyList<TrainingColumn> Columns { get; }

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

    private bool CanStart() => DatasetProblem is null && UltralyticsReady && !IsInstalling && !StartCommand.IsRunning && !ExportWeightsCommand.IsRunning;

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
            Patience = (int)Patience,
            Optimizer = Optimizer?.Value is TrainingOptimizer optimizer ? optimizer : TrainingOptimizer.Automatic,
            LearningRate = (double)LearningRate,
            CosineLearningRate = CosineLearningRate,
            HueShift = (double)HueShift,
            FlipLeftRight = (double)FlipLeftRight
        };
        EpochRows.Clear();
        _epochs.Clear();
        _finalScores = null;
        ShowHints([]);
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
        ShowResult(result with { RunFolder = RunFolder }, training: false);
    }

    private bool CanExportWeights() => LeftWeights is not null && !StartCommand.IsRunning;

    [RelayCommand(CanExecute = nameof(CanUseModel))]
    private void UseModel()
    {
        if (OnnxPath is { } path)
        {
            _useModel(path, _datasetId);
            string node = _task switch
            {
                YoloTask.Segment => "YOLO segmentation",
                YoloTask.Classify => "YOLO classifier",
                _ => "YOLO detector"
            };
            ResultText = $"The model is in the {node} node (Ctrl+Z undoes it).";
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
        _installing?.Cancel();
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
                EpochRows.Insert(0, Row(epoch.Epoch.ToString(CultureInfo.InvariantCulture), epoch.Metrics, Columns)); // the newest on top
                ProgressText = $"Epoch {epoch.Epoch} / {epoch.Epochs} done";
                _epochs.Add(epoch);
                // While it runs: only what is worth a Stop (overfitting, not learning); the rest at the end.
                ShowHints(TrainingDiagnosis.Diagnose(_epochs, _task, finished: false));
                break;
            case TrainingFinal final:
                // The model one gets: the best weights validated once more after the last epoch.
                TrainingEpochRow best = Row("best", final.Metrics, Columns);
                EpochRows.Insert(0, best);
                _finalScores = string.Join(", ", Columns.Take(2).Select((c, i) => $"{c.Header} {best.Values[i]}"));
                break;
            case TrainingExported exported:
                AddLog($"Exported: {exported.OnnxPath}");
                break;
        }
    }

    private void ShowHints(IReadOnlyList<TrainingHint> hints)
    {
        HintText = string.Join(Environment.NewLine, hints.Select(h => h.Text));
        HintIsWarning = hints.Any(h => h.Warning);
    }

    /// <param name="training">The end of a training (not of an export): the hints about the whole run.</param>
    private void ShowResult(TrainingResult result, bool training = true)
    {
        RunFolder = result.RunFolder ?? RunFolder;
        if (training && _epochs.Count > 0 && result.Outcome != TrainingOutcome.Failed)
        {
            // Stopped by the user: "stopped early by Patience" would be wrong.
            ShowHints(TrainingDiagnosis.Diagnose(_epochs, _task, finished: true)
                .Where(h => result.Outcome == TrainingOutcome.Succeeded || h.Finding != TrainingFinding.StoppedEarly).ToList());
        }
        switch (result.Outcome)
        {
            case TrainingOutcome.Succeeded:
                OnnxPath = result.OnnxPath;
                LeftWeights = null;
                ProgressText = "Done.";
                ResultText = $"The model is ready{(_finalScores is { } scores ? $" ({scores})" : "")}: {result.OnnxPath}. " +
                             "Use in graph puts it into the graph.";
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
                if (result.Error is { } error && YoloTraining.IsNumPyMismatch(error))
                {
                    // Not a problem of the data or the settings, but of the Python packages: the check names them
                    // and shows the pip command (under Python, above).
                    ResultText += "\nA package of this Python does not fit its NumPy version - see Python above for the command that fixes it.";
                    _ = CheckPythonAsync();
                }
                break;
        }
        ExportWeightsCommand.NotifyCanExecuteChanged();
        StartCommand.NotifyCanExecuteChanged();
    }

    private static TrainingEpochRow Row(string label, IReadOnlyDictionary<string, double> metrics, IReadOnlyList<TrainingColumn> columns) =>
        new(label, columns.Select(c => metrics.TryGetValue(c.Metric, out double v)
            ? v.ToString("0.000", CultureInfo.InvariantCulture)
            : "-").ToList());

    /// <summary>The validation numbers Ultralytics reports for the task (keys of its trainer.metrics / loss items).</summary>
    private static IReadOnlyList<TrainingColumn> ColumnsFor(YoloTask task)
    {
        if (task == YoloTask.Classify)
        {
            return
            [
                new("Top-1", "Share of validation pictures whose most likely class is the right one (0..1, higher = better)", "metrics/accuracy_top1"),
                new("Top-5", "Share whose right class is among the five most likely ones (with five or fewer classes always 1)", "metrics/accuracy_top5"),
                new("Val loss", "Error on the validation pictures: should go down; going up while Loss falls = overfitting", "val/loss"),
                new("Loss", "Training error: should go down", "train/loss")
            ];
        }
        var columns = new List<TrainingColumn>
        {
            new("mAP50", "Mean average precision at IoU 0.5: how well the model finds the objects of the validation images (0..1, higher = better)", "metrics/mAP50(B)"),
            new("mAP50-95", "The same, averaged over stricter box overlaps (IoU 0.5 to 0.95): also how exact the boxes are", "metrics/mAP50-95(B)")
        };
        if (task == YoloTask.Segment)
        {
            columns.Add(new("Mask mAP50", "The same as mAP50 for the outlines (masks) instead of the boxes", "metrics/mAP50(M)"));
        }
        columns.Add(new("Precision", "Share of the found objects that are right", "metrics/precision(B)"));
        columns.Add(new("Recall", "Share of the objects that were found", "metrics/recall(B)"));
        columns.Add(new("Box loss", "Training error of the boxes: should go down", "train/box_loss"));
        return columns;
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

        // tqdm: "45%|####   | 27/60 [00:10<00:12, 2.6it/s]"; Ultralytics' own bar (8.3+): "45% [line] 27/60 2.6it/s 0:10<0:12"
        // or "4.0s/it" when a step takes longer than a second.
        static bool IsProgressBar(string text) =>
            text.Contains("%|", StringComparison.Ordinal) || text.Contains("it/s", StringComparison.Ordinal)
            || text.Contains("s/it", StringComparison.Ordinal);
        static bool SameBar(string a, string b) => a.Length >= 12 && b.Length >= 12 && a.AsSpan(0, 12).SequenceEqual(b.AsSpan(0, 12));
    }

    private int Count(string split)
    {
        // Classification: split/class/picture; the others: images/split/picture.
        string folder = _task == YoloTask.Classify ? Path.Combine(_datasetFolder, split) : Path.Combine(_datasetFolder, "images", split);
        return !Directory.Exists(folder) ? 0
            : _task == YoloTask.Classify ? Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Count()
            : Directory.EnumerateFiles(folder).Count();
    }
}
