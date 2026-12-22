using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using VisionNodes.Core.Batch;
using VisionNodes.Core.IO;
using VisionNodes.Core.Nodes.IO;
using VisionNodes.Core.Scripting;

namespace VisionNodes.Core.Training;

/// <summary>The model to start from: YOLO11 pretrained on COCO, in five sizes (larger = better and slower).</summary>
public enum YoloModelSize
{
    [Description("n - nano: fastest, for the processor")]
    Nano,
    [Description("s - small")]
    Small,
    [Description("m - medium")]
    Medium,
    [Description("l - large: needs a graphics card")]
    Large,
    [Description("x - extra large: needs a graphics card")]
    ExtraLarge
}

/// <summary>
/// What the model learns: boxes (a Dataset node with Shapes = Boxes), outlines (Shapes = Polygons) or one class per
/// picture (Format = Classification).
/// </summary>
public enum YoloTask
{
    [Description("Detection: boxes")]
    Detect,
    [Description("Segmentation: outlines")]
    Segment,
    [Description("Classification: one class per picture")]
    Classify
}

/// <summary>Where the training runs.</summary>
public enum TrainingDevice
{
    [Description("Automatic: the graphics card if PyTorch can use one, else the processor")]
    Automatic,
    [Description("Processor")]
    Processor,
    [Description("Graphics card (CUDA; Apple: MPS)")]
    GraphicsCard
}

/// <summary>
/// How the weights are moved after each step. Automatic lets Ultralytics choose the optimizer AND its learning rate
/// (AdamW for short trainings, SGD for long ones) - and it then ignores a learning rate set here.
/// </summary>
public enum TrainingOptimizer
{
    [Description("Automatic (recommended): Ultralytics chooses it and its learning rate")]
    Automatic,
    [Description("SGD: classic, for long trainings (learning rate ~0.01)")]
    Sgd,
    [Description("AdamW: fast start, for short trainings (learning rate ~0.001)")]
    AdamW
}

/// <summary>How to train: the data set (a folder with data.yaml written by a Dataset node) and the settings.</summary>
public sealed record YoloTrainingOptions
{
    /// <summary>The data set's folder: data.yaml, images/train, images/val, labels/... (classification: train/class, val/class).</summary>
    public required string DatasetFolder { get; init; }

    /// <summary>Where the runs go: one folder per run inside (weights, plots, results.csv).</summary>
    public required string OutputFolder { get; init; }

    /// <summary>The run's folder name; null = model and time ("yolo11n-20261205-1530").</summary>
    public string? RunName { get; init; }

    public YoloTask Task { get; init; } = YoloTask.Detect;

    public YoloModelSize Size { get; init; } = YoloModelSize.Nano;
    public int Epochs { get; init; } = 50;
    public int ImageSize { get; init; } = 640;

    /// <summary>Pictures per step; -1 = as many as the graphics card's memory allows (on the processor: 16).</summary>
    public int Batch { get; init; } = 16;

    /// <summary>Stop early after this many epochs without improvement.</summary>
    public int Patience { get; init; } = 20;

    public TrainingDevice Device { get; init; } = TrainingDevice.Automatic;

    // ---- advanced: Ultralytics' defaults, so that leaving them alone trains as Ultralytics would ----

    public TrainingOptimizer Optimizer { get; init; } = TrainingOptimizer.Automatic;

    /// <summary>The learning rate at the start (Ultralytics' lr0). Used only with a chosen optimizer, see <see cref="TrainingOptimizer"/>.</summary>
    public double LearningRate { get; init; } = 0.01;

    /// <summary>Lower the learning rate along a cosine curve instead of a straight line (Ultralytics' cos_lr).</summary>
    public bool CosineLearningRate { get; init; }

    /// <summary>
    /// Augmentation: how far the hue of a training picture may be turned (0..0.5 of the colour circle; Ultralytics'
    /// hsv_h). 0 when the colour defines the class - fire turned blue is no fire any more.
    /// </summary>
    public double HueShift { get; init; } = 0.015;

    /// <summary>Augmentation: the share of training pictures mirrored left-right (0..1; Ultralytics' fliplr).</summary>
    public double FlipLeftRight { get; init; } = 0.5;

    /// <summary>The usual starting learning rate of an optimizer (SGD 0.01, AdamW 0.001).</summary>
    public static double DefaultLearningRate(TrainingOptimizer optimizer) => optimizer == TrainingOptimizer.AdamW ? 0.001 : 0.01;

    /// <summary>The pretrained weights Ultralytics downloads on first use ("yolo11n.pt", "yolo11s-seg.pt", "yolo11n-cls.pt"...).</summary>
    public string BaseModel => "yolo11" + Size switch
    {
        YoloModelSize.Nano => "n",
        YoloModelSize.Small => "s",
        YoloModelSize.Medium => "m",
        YoloModelSize.Large => "l",
        _ => "x"
    } + Task switch
    {
        YoloTask.Segment => "-seg",
        YoloTask.Classify => "-cls",
        _ => ""
    } + ".pt";

    /// <summary>The input size a task usually trains at: 224 for classification (as Ultralytics' own models), else 640.</summary>
    public static int DefaultImageSize(YoloTask task) => task == YoloTask.Classify ? 224 : 640;
}

/// <summary>Something the training reported.</summary>
public abstract record TrainingEvent;

/// <summary>A line Python / Ultralytics printed (its log).</summary>
public sealed record TrainingLog(string Line) : TrainingEvent;

/// <summary>Ultralytics is there and works: its version.</summary>
public sealed record TrainingVersion(string Version) : TrainingEvent;

/// <summary>The data was checked, the model loaded: training begins (in <paramref name="RunFolder"/>).</summary>
public sealed record TrainingStarted(string RunFolder, int Epochs, string Device) : TrainingEvent;

/// <summary>Progress inside an epoch (sent about twice a second).</summary>
public sealed record TrainingBatch(int Epoch, int Epochs, int Batch, int Batches) : TrainingEvent;

/// <summary>An epoch is done, with its validation numbers ("metrics/mAP50(B)", "val/box_loss", ...).</summary>
public sealed record TrainingEpoch(int Epoch, int Epochs, IReadOnlyDictionary<string, double> Metrics) : TrainingEvent;

/// <summary>
/// After the last epoch Ultralytics validates the best weights (best.pt) once more: their numbers - the model one
/// gets. Not an epoch: nothing was trained before it.
/// </summary>
public sealed record TrainingFinal(IReadOnlyDictionary<string, double> Metrics) : TrainingEvent;

/// <summary>The model is saved as ONNX.</summary>
public sealed record TrainingExported(string OnnxPath, string Weights) : TrainingEvent;

public enum TrainingOutcome
{
    Succeeded,
    Cancelled,
    Failed
}

/// <param name="RunFolder">The run's folder (known once training started).</param>
/// <param name="Weights">The best weights so far (best.pt) - also after a cancelled or failed run, if any were saved.</param>
public sealed record TrainingResult(TrainingOutcome Outcome, string? OnnxPath, string? Weights, string? RunFolder, string? Error);

/// <summary>What <see cref="YoloTraining.CheckUltralyticsAsync"/> found.</summary>
/// <param name="Version">Ultralytics' version; null = it does not import.</param>
/// <param name="ImportError">Why "import ultralytics" failed ("ModuleNotFoundError: ..." = not installed).</param>
/// <param name="Broken">Installed packages Ultralytics trains with that do not load (one per pip package).</param>
public sealed record UltralyticsCheck(string? Version, string? ImportError, IReadOnlyList<BrokenPackage> Broken)
{
    public bool Ready => Version is not null && Broken.Count == 0;

    /// <summary>The installed PyTorch and what it can train on; null when it did not load.</summary>
    public TorchInfo? Torch { get; init; }
}

/// <summary>PyTorch as the check found it.</summary>
/// <param name="Version">"2.5.1+cu126", "2.5.1+cpu"...</param>
/// <param name="Cuda">The CUDA version it was built for; null = a build for the processor only.</param>
/// <param name="CudaAvailable">It can use an NVIDIA card now (built with CUDA, a card and a fitting driver present).</param>
/// <param name="Device">The NVIDIA card it uses ("NVIDIA GeForce RTX 2080").</param>
/// <param name="Mps">Apple's graphics (Metal) is available.</param>
public sealed record TorchInfo(string Version, string? Cuda, bool CudaAvailable, string? Device, bool Mps);

/// <param name="Module">What was imported ("matplotlib.pyplot").</param>
/// <param name="Package">Its pip package ("matplotlib"; "opencv-python" for cv2).</param>
public sealed record BrokenPackage(string Module, string Package, string Error);

/// <summary>
/// Trains a YOLO detection model on a data set written by a Dataset node, with Ultralytics in the user's own Python
/// (installed by the user: pip install ultralytics), and exports it as ONNX for the YOLO detector node.
/// </summary>
/// <remarks>
/// <para>
/// Not in the Python nodes' sandbox, on purpose: training needs the graphics card, downloads the pretrained weights
/// (network) and writes the run's files. What runs is the script below, written by the app - no code from a project.
/// </para>
/// <para>
/// Ultralytics is never given the data set's own data.yaml: that file can hold Python code ("download: ..."), which
/// Ultralytics runs without asking when the pictures are not where the file says. Only the class names are read from
/// it; the run gets a data.yaml written here.
/// </para>
/// <para>
/// Progress comes from Ultralytics' callbacks as lines "@@VISIONNODES@@ {json}" on standard output; everything else
/// is its log. Cancelling ends Python and everything it started (the data loader's worker processes).
/// </para>
/// </remarks>
public static class YoloTraining
{
    private const string EventPrefix = "@@VISIONNODES@@ ";

    /// <summary>ANSI escape sequences (colours, "erase line" ESC[K, cursor moves) that terminals interpret.</summary>
    private static readonly Regex AnsiCodes = new(@"\x1B(?:\[[0-?]*[ -/]*[@-~]|[@-Z\\-_])", RegexOptions.Compiled);

    /// <summary>
    /// Can this data set be trained on? Null = yes; else why not, in words for the user.
    /// </summary>
    public static string? CheckDataset(DatasetNode dataset)
    {
        if (string.IsNullOrWhiteSpace(dataset.Folder))
        {
            return "The Dataset node has no Folder: set it, then run the batch to write the data set.";
        }
        if (dataset.Format is not (DatasetFormat.Yolo or DatasetFormat.Classification))
        {
            return "Training needs the YOLO or the Classification format: set the Dataset node's Format and run the batch again.";
        }
        return CheckFolder(dataset.Folder, TaskOf(dataset));
    }

    /// <summary>
    /// What a model trained on this data set learns: one class per picture (Format = Classification), else its
    /// Shapes - boxes or outlines (polygons).
    /// </summary>
    public static YoloTask TaskOf(DatasetNode dataset) =>
        dataset.Format == DatasetFormat.Classification ? YoloTask.Classify
        : dataset.Shapes == AnnotationShape.Polygons ? YoloTask.Segment : YoloTask.Detect;

    /// <summary>
    /// The written data set: data.yaml and images in both splits; for classification train/class and val/class
    /// folders with images, at least two classes.
    /// </summary>
    public static string? CheckFolder(string folder, YoloTask task = YoloTask.Detect)
    {
        if (task == YoloTask.Classify)
        {
            return CheckClassFolders(folder);
        }
        if (!File.Exists(Path.Combine(folder, "data.yaml")))
        {
            return $"No data set in {folder} yet: run the batch (Batch > Run) to write it, then train.";
        }
        if (DatasetWriter.ReadClasses(File.ReadAllText(Path.Combine(folder, "data.yaml"))) is null)
        {
            return $"The data.yaml in {folder} was not written by a Dataset node: run the batch (Batch > Run) to write the data set, then train.";
        }
        if (!HasImages(Path.Combine(folder, "images", "train")))
        {
            return "The data set has no training images: run the batch to write it.";
        }
        if (!HasImages(Path.Combine(folder, "images", "val")))
        {
            return "The data set has no validation images: set Validation (%) above 0 in the Dataset node and run the batch again.";
        }
        return null;

        static bool HasImages(string path) => Directory.Exists(path) && Directory.EnumerateFiles(path).Any();
    }

    /// <summary>Classification: Ultralytics reads the classes from the folder names in train (and val).</summary>
    private static string? CheckClassFolders(string folder)
    {
        string[] train = ClassesWithImages(Path.Combine(folder, "train"));
        if (train.Length == 0)
        {
            return $"No data set in {folder} yet: run the batch (Batch > Run) to write it, then train.";
        }
        if (train.Length < 2)
        {
            return $"The data set has one class only ({train[0]}): a classifier needs at least two - e.g. pictures " +
                   "without objects (Background class) besides the ones with.";
        }
        if (ClassesWithImages(Path.Combine(folder, "val")).Length == 0)
        {
            return "The data set has no validation images: set Validation (%) above 0 in the Dataset node and run the batch again.";
        }
        return null;

        static string[] ClassesWithImages(string split) => Directory.Exists(split)
            ? Directory.EnumerateDirectories(split).Where(d => Directory.EnumerateFiles(d).Any())
                .Select(Path.GetFileName).OfType<string>().Order(StringComparer.Ordinal).ToArray()
            : [];
    }

    /// <summary>Where runs go when the user picks nothing: "models" next to the data set's folder.</summary>
    public static string DefaultOutputFolder(string datasetFolder) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(datasetFolder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) ?? datasetFolder, "models");

    /// <summary>
    /// Is Ultralytics there, and do the packages it trains with load? Takes seconds (PyTorch).
    /// </summary>
    /// <remarks>
    /// "import ultralytics" alone is not enough: some packages are imported only once training starts (matplotlib
    /// for fonts and plots, scipy...). A package built for NumPy 1.x under NumPy 2 ("numpy.core.multiarray failed to
    /// import") then stops the training after the user pressed Start - with a message that does not say what to do.
    /// A package that is NOT installed is not reported: Ultralytics installs or asks for what it misses itself.
    /// </remarks>
    public static async Task<UltralyticsCheck> CheckUltralyticsAsync(PythonInterpreter python, CancellationToken cancellationToken,
        IReadOnlyDictionary<string, string>? environment = null)
    {
        var lines = new List<string>();
        await RunPythonAsync(python, ["-c", CheckScript], workingFolder: null, environment, line => lines.Add(line), cancellationToken);
        string? json = lines.LastOrDefault(l => l.StartsWith("CHECK ", StringComparison.Ordinal))?["CHECK ".Length..];
        if (json is null)
        {
            return new UltralyticsCheck(null, lines.LastOrDefault() ?? "Python printed nothing.", []);
        }
        JsonNode data = JsonNode.Parse(json)!;
        var broken = new List<BrokenPackage>();
        foreach (JsonNode? item in data["broken"]?.AsArray() ?? [])
        {
            string module = item!["module"]!.GetValue<string>();
            string package = PackageOf(module);
            if (broken.All(b => b.Package != package))
            {
                broken.Add(new BrokenPackage(module, package, item["error"]!.GetValue<string>()));
            }
        }
        TorchInfo? torch = data["torch"] is JsonObject t
            ? new TorchInfo(t["version"]!.GetValue<string>(), t["cuda"]?.GetValue<string>(), t["cuda_available"]!.GetValue<bool>(),
                t["device"]?.GetValue<string>(), t["mps"]!.GetValue<bool>())
            : null;
        return new UltralyticsCheck(data["version"]?.GetValue<string>(), data["error"]?.GetValue<string>(), broken) { Torch = torch };

        // The pip name of an import name.
        static string PackageOf(string module) => module.Split('.')[0] switch
        {
            "cv2" => "opencv-python",
            "PIL" => "pillow",
            "yaml" => "pyyaml",
            var name => name
        };
    }

    /// <summary>
    /// What the user can do about a check that is not ready (null when it is ready): the reason and a pip command
    /// for this interpreter, ready to copy.
    /// </summary>
    public static string? Advice(UltralyticsCheck check, PythonInterpreter python)
    {
        if (check.Version is null)
        {
            return check.ImportError is { } error && !error.StartsWith("ModuleNotFoundError", StringComparison.Ordinal)
                ? $"Ultralytics is installed but does not load ({error}). Fix updates it - the same as this command:\n{python.PipCommand("--upgrade ultralytics")}"
                : "Ultralytics is not installed in this Python. Install puts it there (with PyTorch - a few GB) - the same as: pip install ultralytics";
        }
        if (check.Broken.Count == 0)
        {
            return null;
        }
        string names = string.Join(", ", check.Broken.Select(b => b.Package));
        string command = python.PipCommand("--upgrade " + string.Join(" ", check.Broken.Select(b => b.Package)));
        bool numpy = check.Broken.Any(b => IsNumPyMismatch(b.Error));
        return numpy
            ? $"Ultralytics {check.Version} is installed, but {names} was built for another NumPy version than the one in this " +
              $"Python, so training would stop with \"numpy.core.multiarray failed to import\". Fix updates it - the same as this command:\n{command}"
            : $"Ultralytics {check.Version} is installed, but {names} does not load ({check.Broken[0].Error}). " +
              $"Fix updates it - the same as this command:\n{command}";
    }

    /// <summary>The errors of a package compiled against another major version of NumPy (1.x vs 2.x).</summary>
    public static bool IsNumPyMismatch(string error) =>
        error.Contains("numpy.core.multiarray", StringComparison.Ordinal) || error.Contains("_ARRAY_API", StringComparison.Ordinal)
        || error.Contains("compiled using NumPy", StringComparison.Ordinal) || error.Contains("numpy.dtype size changed", StringComparison.Ordinal);

    /// <summary>
    /// The check run with "python -c": imports Ultralytics, then the packages it uses only while training, and prints
    /// one line "CHECK {json}". Not-installed packages are skipped (see <see cref="CheckUltralyticsAsync"/>).
    /// </summary>
    private const string CheckScript = """
        import importlib, json, sys
        result = {"version": None, "error": None, "broken": []}
        try:
            import ultralytics
            result["version"] = str(ultralytics.__version__)
        except Exception as error:
            result["error"] = f"{type(error).__name__}: {error}"
        if result["version"] is not None:
            try:
                import matplotlib
                matplotlib.use("Agg")  # no window: the check must not need a display
            except Exception:
                pass
            for module in ("numpy", "cv2", "PIL.Image", "yaml", "torch", "torchvision", "scipy", "matplotlib.pyplot", "matplotlib.font_manager"):
                try:
                    importlib.import_module(module)
                except ModuleNotFoundError as error:
                    if error.name != module.split(".")[0]:
                        result["broken"].append({"module": module, "error": f"{type(error).__name__}: {error}"})
                except Exception as error:
                    result["broken"].append({"module": module, "error": f"{type(error).__name__}: {error}"})
            # Where PyTorch can train: an NVIDIA card (CUDA), Apple's graphics (MPS) or only the processor.
            try:
                import torch
                cuda = bool(torch.cuda.is_available())
                mps = getattr(torch.backends, "mps", None)
                result["torch"] = {
                    "version": str(torch.__version__),
                    "cuda": torch.version.cuda,
                    "cuda_available": cuda,
                    "device": torch.cuda.get_device_name(0) if cuda else None,
                    "mps": bool(mps is not None and mps.is_available()),
                }
            except Exception:
                pass
        sys.stdout.write("CHECK " + json.dumps(result) + "\n")
        """;

    /// <summary>Trains, then exports the best weights as ONNX.</summary>
    /// <param name="workingFolder">Python's current folder: Ultralytics downloads the pretrained weights there (kept for the next run).</param>
    /// <param name="environment">Extra environment variables for Python (tests: a stand-in Ultralytics on PYTHONPATH).</param>
    public static Task<TrainingResult> TrainAsync(PythonInterpreter python, YoloTrainingOptions options, string workingFolder,
        IProgress<TrainingEvent> progress, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? environment = null)
    {
        string name = options.RunName ?? $"{Path.GetFileNameWithoutExtension(options.BaseModel)}-{DateTime.Now:yyyyMMdd-HHmmss}";
        var config = new JsonObject
        {
            ["mode"] = "train",
            ["model"] = options.BaseModel,
            // Classification takes the folder itself (train/class, val/class); for the others RunScriptAsync writes a data.yaml.
            ["data"] = options.Task == YoloTask.Classify ? Path.GetFullPath(options.DatasetFolder) : null,
            ["epochs"] = options.Epochs,
            ["imgsz"] = options.ImageSize,
            ["batch"] = options.Batch,
            ["patience"] = options.Patience,
            ["project"] = Path.GetFullPath(options.OutputFolder),
            ["name"] = name,
            ["device"] = DeviceArgument(options.Device),
            ["optimizer"] = options.Optimizer switch
            {
                TrainingOptimizer.Sgd => "SGD",
                TrainingOptimizer.AdamW => "AdamW",
                _ => "auto"
            },
            // With "auto" Ultralytics would ignore it (and say so in the log): not sent at all then.
            ["lr0"] = options.Optimizer == TrainingOptimizer.Automatic ? null : Math.Clamp(options.LearningRate, 1e-6, 1.0),
            ["cos_lr"] = options.CosineLearningRate,
            ["hsv_h"] = Math.Clamp(options.HueShift, 0, 0.5),
            ["fliplr"] = Math.Clamp(options.FlipLeftRight, 0, 1)
        };
        string? dataYaml = null;
        if (options.Task != YoloTask.Classify)
        {
            string dataset = Path.GetFullPath(options.DatasetFolder);
            if (CheckFolder(dataset, options.Task) is { } problem)
            {
                return Task.FromResult(new TrainingResult(TrainingOutcome.Failed, null, null, null, problem));
            }
            dataYaml = DatasetWriter.DataYaml(DatasetWriter.ReadClasses(File.ReadAllText(Path.Combine(dataset, "data.yaml")))!, dataset);
        }
        return RunScriptAsync(python, config, workingFolder, progress, environment, cancellationToken, dataYaml);
    }

    /// <summary>Exports weights (e.g. the best of a cancelled run) as ONNX.</summary>
    public static Task<TrainingResult> ExportAsync(PythonInterpreter python, string weights, int imageSize, string workingFolder,
        IProgress<TrainingEvent> progress, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? environment = null)
    {
        var config = new JsonObject { ["mode"] = "export", ["weights"] = Path.GetFullPath(weights), ["imgsz"] = imageSize };
        return RunScriptAsync(python, config, workingFolder, progress, environment, cancellationToken);
    }

    private static string? DeviceArgument(TrainingDevice device) => device switch
    {
        TrainingDevice.Processor => "cpu",
        TrainingDevice.GraphicsCard => OperatingSystem.IsMacOS() ? "mps" : "0",
        _ => null // Ultralytics chooses
    };

    /// <summary>The weights a run saved: best.pt, else last.pt; null = none yet.</summary>
    public static string? SavedWeights(string? runFolder)
    {
        if (runFolder is null)
        {
            return null;
        }
        return new[] { "best.pt", "last.pt" }.Select(f => Path.Combine(runFolder, "weights", f)).FirstOrDefault(File.Exists);
    }

    private static async Task<TrainingResult> RunScriptAsync(PythonInterpreter python, JsonObject config, string workingFolder,
        IProgress<TrainingEvent> progress, IReadOnlyDictionary<string, string>? environment, CancellationToken cancellationToken,
        string? dataYaml = null)
    {
        // The script and its settings in a temporary folder of their own: nothing of the app's lands in the run.
        string folder = Path.Combine(Path.GetTempPath(), "visionnodes-training", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        Directory.CreateDirectory(workingFolder);
        string script = Path.Combine(folder, "train_yolo.py");
        string settings = Path.Combine(folder, "settings.json");
        await File.WriteAllTextAsync(script, Script, cancellationToken);
        if (dataYaml is not null)
        {
            string data = Path.Combine(folder, "data.yaml");
            await File.WriteAllTextAsync(data, dataYaml, cancellationToken);
            config["data"] = data;
        }
        await File.WriteAllTextAsync(settings, config.ToJsonString(), cancellationToken);

        string? runFolder = null, onnx = null, weights = null, error = null;
        void OnLine(string raw)
        {
            // Terminal colour / "erase line" codes mean nothing in a text box.
            string line = AnsiCodes.Replace(raw, "");
            // A progress bar ends with \r instead of \n, so an event printed after it lands on ITS line:
            // "  8/10  0G ... 46/60 4.0s/it@@VISIONNODES@@ {...}". The prefix is looked for anywhere.
            int at = line.IndexOf(EventPrefix, StringComparison.Ordinal);
            string text = at < 0 ? line : line[..at];
            if (!string.IsNullOrWhiteSpace(text))
            {
                progress.Report(new TrainingLog(text.TrimEnd()));
            }
            if (at < 0)
            {
                return;
            }
            TrainingEvent? parsed = Parse(line[(at + EventPrefix.Length)..], out string? problem);
            error ??= problem;
            switch (parsed)
            {
                case TrainingStarted started:
                    runFolder = started.RunFolder;
                    break;
                case TrainingExported exported:
                    onnx = exported.OnnxPath;
                    weights = exported.Weights;
                    break;
            }
            if (parsed is not null)
            {
                progress.Report(parsed);
            }
        }

        try
        {
            int exit = await RunPythonAsync(python, ["-u", script, settings], workingFolder, environment, OnLine, cancellationToken);
            if (exit == 0 && onnx is not null && File.Exists(onnx))
            {
                return new TrainingResult(TrainingOutcome.Succeeded, onnx, weights, runFolder, null);
            }
            return new TrainingResult(TrainingOutcome.Failed, null, SavedWeights(runFolder), runFolder,
                error ?? $"Python ended with code {exit} - see the log.");
        }
        catch (OperationCanceledException)
        {
            return new TrainingResult(TrainingOutcome.Cancelled, null, SavedWeights(runFolder), runFolder, null);
        }
        finally
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (IOException)
            {
                // A temporary folder: left for the system's cleanup.
            }
        }
    }

    /// <summary>One event line's JSON -> the event; an "error" event -> null and its message.</summary>
    public static TrainingEvent? Parse(string json, out string? error)
    {
        error = null;
        JsonObject? data;
        try
        {
            data = JsonNode.Parse(json) as JsonObject;
        }
        catch (JsonException)
        {
            return new TrainingLog(json);
        }
        if (data is null)
        {
            return null;
        }
        int Int(string key) => data[key]?.GetValue<int>() ?? 0;
        string Text(string key) => data[key]?.GetValue<string>() ?? "";
        switch (Text("kind"))
        {
            case "version":
                return new TrainingVersion(Text("version"));
            case "started":
                return new TrainingStarted(Text("save_dir"), Int("epochs"), Text("device"));
            case "batch":
                return new TrainingBatch(Int("epoch"), Int("epochs"), Int("batch"), Int("batches"));
            case "epoch":
                return new TrainingEpoch(Int("epoch"), Int("epochs"), Metrics());
            case "final":
                return new TrainingFinal(Metrics());
            case "exported":
                return new TrainingExported(Text("onnx"), Text("best"));
            case "error":
                error = Text("message");
                return new TrainingLog("Error: " + error);
            default:
                return null;
        }

        Dictionary<string, double> Metrics()
        {
            var metrics = new Dictionary<string, double>(StringComparer.Ordinal);
            if (data["metrics"] is JsonObject values)
            {
                foreach ((string key, JsonNode? value) in values)
                {
                    if (value is JsonValue number && number.TryGetValue(out double d))
                    {
                        metrics[key] = d;
                    }
                }
            }
            return metrics;
        }
    }

    /// <summary>
    /// Runs the interpreter and hands every line it prints - standard output and error - to <paramref name="line"/>.
    /// Lines end at \n or \r: progress bars redraw one line with \r. Cancelling ends Python and its child processes.
    /// </summary>
    /// <param name="workingFolder">Null: <see cref="Programs.NeutralFolder"/>.</param>
    private static async Task<int> RunPythonAsync(PythonInterpreter python, IReadOnlyList<string> arguments, string? workingFolder,
        IReadOnlyDictionary<string, string>? environment, Action<string> line, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(python.Executable)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true, // nothing may wait for an answer: the input is closed at once
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        start.WorkingDirectory = workingFolder ?? Programs.NeutralFolder;
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }
        start.Environment["PYTHONIOENCODING"] = "utf-8";
        start.Environment["PYTHONUNBUFFERED"] = "1";
        foreach ((string key, string value) in environment ?? new Dictionary<string, string>())
        {
            start.Environment[key] = value;
        }

        using var process = new Process { StartInfo = start };
        try
        {
            process.Start();
        }
        catch (Win32Exception ex)
        {
            throw new InvalidOperationException($"'{python.Executable}' could not be started: {ex.Message}", ex);
        }
        process.StandardInput.Close();
        var gate = new object();
        void Report(string text)
        {
            lock (gate) // two readers (output, error), one receiver
            {
                line(text);
            }
        }
        Task output = ReadLinesAsync(process.StandardOutput, Report);
        Task errors = ReadLinesAsync(process.StandardError, Report);
        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
            {
                // Already finished.
            }
            throw;
        }
        await Task.WhenAll(output, errors);
        return process.ExitCode;
    }

    private static async Task ReadLinesAsync(StreamReader reader, Action<string> line)
    {
        var buffer = new char[4096];
        var current = new StringBuilder();
        int count;
        while ((count = await reader.ReadAsync(buffer)) > 0)
        {
            for (int i = 0; i < count; i++)
            {
                char c = buffer[i];
                if (c is '\n' or '\r')
                {
                    if (current.Length > 0)
                    {
                        line(current.ToString());
                        current.Clear();
                    }
                }
                else
                {
                    current.Append(c);
                }
            }
        }
        if (current.Length > 0)
        {
            line(current.ToString());
        }
    }

    /// <summary>The script Python runs: train (or only export) and report through Ultralytics' callbacks.</summary>
    internal const string Script = """
        # Written and started by VisionNodes: trains a YOLO detection model with Ultralytics and exports it as ONNX.
        import json
        import sys
        import time

        PREFIX = "@@VISIONNODES@@ "


        def emit(kind, **values):
            print(PREFIX + json.dumps({"kind": kind, **values}), flush=True)


        def numbers(values):
            result = {}
            for key, value in (values or {}).items():
                try:
                    result[str(key)] = float(value)
                except (TypeError, ValueError):
                    pass
            return result


        def export(weights, imgsz):
            from ultralytics import YOLO
            # opset 12, a fixed input size, no NMS inside the model: what OpenCV's DNN module runs best.
            path = YOLO(weights).export(format="onnx", imgsz=imgsz, opset=12, dynamic=False, simplify=True)
            emit("exported", onnx=str(path), best=str(weights))


        def train(config):
            from ultralytics import YOLO
            model = YOLO(config["model"])
            state = {"batch": 0, "last": 0.0, "trained": False}

            def on_pretrain_routine_end(trainer):
                emit("started", save_dir=str(trainer.save_dir), epochs=int(trainer.epochs), device=str(trainer.device))

            def on_train_epoch_start(trainer):
                state["batch"] = 0

            def on_train_batch_end(trainer):
                state["batch"] += 1
                now = time.monotonic()
                if now - state["last"] >= 0.5:
                    state["last"] = now
                    emit("batch", epoch=int(trainer.epoch) + 1, epochs=int(trainer.epochs), batch=state["batch"],
                         batches=len(trainer.train_loader))

            def on_train_epoch_end(trainer):
                state["trained"] = True

            def on_fit_epoch_end(trainer):
                metrics = numbers(trainer.metrics)
                if not state["trained"]:
                    # Ultralytics' final validation of best.pt calls this callback too - with no training before it.
                    emit("final", metrics=metrics)
                    return
                state["trained"] = False
                try:
                    metrics.update(numbers(trainer.label_loss_items(trainer.tloss, prefix="train")))
                except Exception:
                    pass
                emit("epoch", epoch=int(trainer.epoch) + 1, epochs=int(trainer.epochs), metrics=metrics)

            model.add_callback("on_pretrain_routine_end", on_pretrain_routine_end)
            model.add_callback("on_train_epoch_start", on_train_epoch_start)
            model.add_callback("on_train_batch_end", on_train_batch_end)
            model.add_callback("on_train_epoch_end", on_train_epoch_end)
            model.add_callback("on_fit_epoch_end", on_fit_epoch_end)

            arguments = dict(data=config["data"], epochs=config["epochs"], imgsz=config["imgsz"], batch=config["batch"],
                             patience=config["patience"], project=config["project"], name=config["name"], exist_ok=True)
            if config.get("device") is not None:
                arguments["device"] = config["device"]
            # The advanced settings: Ultralytics' own defaults unless changed in the window.
            for key in ("optimizer", "lr0", "cos_lr", "hsv_h", "fliplr"):
                if config.get(key) is not None:
                    arguments[key] = config[key]
            model.train(**arguments)
            best = model.trainer.best if model.trainer.best.exists() else model.trainer.last
            export(str(best), config["imgsz"])


        def main():
            with open(sys.argv[1], encoding="utf-8") as file:
                config = json.load(file)
            try:
                import ultralytics
            except ImportError as error:
                emit("error", message=f"Ultralytics is not installed in this Python ({error}). Install it: pip install ultralytics")
                return 2
            emit("version", version=ultralytics.__version__)
            try:
                if config["mode"] == "export":
                    export(config["weights"], config["imgsz"])
                else:
                    train(config)
            except Exception as error:
                emit("error", message=f"{type(error).__name__}: {error}")
                raise
            return 0


        # Required on Windows: the data loader's worker processes import this file again.
        if __name__ == "__main__":
            sys.exit(main())
        """;
}
