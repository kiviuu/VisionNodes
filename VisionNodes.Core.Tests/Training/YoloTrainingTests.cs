using VisionNodes.Core.IO;
using VisionNodes.Core.Nodes.IO;
using VisionNodes.Core.Scripting;
using VisionNodes.Core.Tests.Export;
using VisionNodes.Core.Tests.Nodes;
using VisionNodes.Core.Training;

namespace VisionNodes.Core.Tests.Training;

/// <summary>
/// Training a YOLO model: the data set checks, the event lines, and the whole run - Python started, progress read,
/// cancelled, failed - with a stand-in "ultralytics" package (the real one needs PyTorch: gigabytes, minutes per run).
/// </summary>
public sealed class YoloTrainingTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "visionnodes-training-tests", Guid.NewGuid().ToString("N"));

    public YoloTrainingTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
            // Temporary files: left for the system's cleanup.
        }
    }

    // ---- the data set ----

    private string Dataset(bool train = true, bool val = true, bool yaml = true)
    {
        string dataset = Path.Combine(_folder, "dataset");
        Directory.CreateDirectory(Path.Combine(dataset, "images", "train"));
        Directory.CreateDirectory(Path.Combine(dataset, "images", "val"));
        if (train)
        {
            File.WriteAllText(Path.Combine(dataset, "images", "train", "a.jpg"), "");
        }
        if (val)
        {
            File.WriteAllText(Path.Combine(dataset, "images", "val", "b.jpg"), "");
        }
        if (yaml)
        {
            File.WriteAllText(Path.Combine(dataset, "data.yaml"), "train: images/train\nval: images/val\nnames:\n  0: 'fire'\n");
        }
        return dataset;
    }

    [Fact]
    public void CheckDataset_SaysWhatIsMissing()
    {
        Assert.Contains("no Folder", YoloTraining.CheckDataset(new DatasetNode()));
        Assert.Contains("YOLO or the Classification format", YoloTraining.CheckDataset(new DatasetNode { Folder = _folder, Format = DatasetFormat.Coco }));
        Assert.Contains("run the batch", YoloTraining.CheckFolder(Dataset(yaml: false)));
    }

    [Fact]
    public void CheckFolder_NeedsBothSplits()
    {
        Assert.Contains("no validation images", YoloTraining.CheckFolder(Dataset(val: false)));
        Assert.Null(YoloTraining.CheckFolder(Dataset()));
    }

    /// <summary>A classification data set: split/class/picture (a new folder each time).</summary>
    private string ClassFolders(string[] train, string[] val)
    {
        string dataset = Path.Combine(_folder, "classes-" + Guid.NewGuid().ToString("N")[..8]);
        foreach ((string split, string[] classes) in new[] { ("train", train), ("val", val) })
        {
            foreach (string name in classes)
            {
                Directory.CreateDirectory(Path.Combine(dataset, split, name));
                File.WriteAllText(Path.Combine(dataset, split, name, "a.jpg"), "");
            }
        }
        return dataset;
    }

    [Fact]
    public void CheckFolder_Classification_NeedsTwoClassesAndValidation()
    {
        Assert.Contains("run the batch", YoloTraining.CheckFolder(Path.Combine(_folder, "nothing"), YoloTask.Classify));
        Assert.Contains("one class only (fire)", YoloTraining.CheckFolder(ClassFolders(["fire"], ["fire"]), YoloTask.Classify));
        Assert.Contains("no validation images", YoloTraining.CheckFolder(ClassFolders(["fire", "background"], []), YoloTask.Classify));
        string good = ClassFolders(["fire", "background"], ["fire"]);
        Assert.Null(YoloTraining.CheckFolder(good, YoloTask.Classify));
        Assert.Null(YoloTraining.CheckDataset(new DatasetNode { Folder = good, Format = DatasetFormat.Classification }));
        Assert.Contains("run the batch", YoloTraining.CheckDataset(new DatasetNode { Folder = good, Format = DatasetFormat.Yolo })); // no data.yaml
    }

    [Fact]
    public void DefaultOutput_IsNextToTheDataSet() =>
        Assert.Equal(Path.Combine(_folder, "models"), YoloTraining.DefaultOutputFolder(Path.Combine(_folder, "dataset") + Path.DirectorySeparatorChar));

    [Fact]
    public void Options_NameTheBaseModel()
    {
        Assert.Equal("yolo11s.pt", new YoloTrainingOptions { DatasetFolder = "d", OutputFolder = "o", Size = YoloModelSize.Small }.BaseModel);
        Assert.Equal("yolo11x-seg.pt", new YoloTrainingOptions
            { DatasetFolder = "d", OutputFolder = "o", Size = YoloModelSize.ExtraLarge, Task = YoloTask.Segment }.BaseModel);
        Assert.Equal("yolo11n-cls.pt", new YoloTrainingOptions { DatasetFolder = "d", OutputFolder = "o", Task = YoloTask.Classify }.BaseModel);
        Assert.Equal(224, YoloTrainingOptions.DefaultImageSize(YoloTask.Classify));
        Assert.Equal(640, YoloTrainingOptions.DefaultImageSize(YoloTask.Detect));
    }

    [Fact]
    public void Task_FollowsTheDataSetsShapes()
    {
        Assert.Equal(YoloTask.Detect, YoloTraining.TaskOf(new DatasetNode { Shapes = AnnotationShape.Boxes }));
        Assert.Equal(YoloTask.Segment, YoloTraining.TaskOf(new DatasetNode { Shapes = AnnotationShape.Polygons }));
        Assert.Equal(YoloTask.Classify, YoloTraining.TaskOf(new DatasetNode { Format = DatasetFormat.Classification, Shapes = AnnotationShape.Polygons }));
    }

    // ---- the run, with a stand-in Ultralytics ----

    /// <summary>
    /// A package named "ultralytics" with the parts the script uses: YOLO(...).add_callback / train / export and a
    /// trainer whose callbacks fire. train() saves best.pt; export() writes the tests' tiny ONNX model. FAKE_MODE
    /// changes its behaviour: "slow" (an epoch takes long - to be cancelled), "fail" (an error in epoch 2).
    /// </summary>
    private Dictionary<string, string> FakeUltralytics(string mode = "ok")
    {
        string packages = Path.Combine(_folder, "fake-packages");
        Directory.CreateDirectory(Path.Combine(packages, "ultralytics"));
        File.Copy(TinyYoloModel.File(), Path.Combine(packages, "tiny.onnx"), overwrite: true);
        File.WriteAllText(Path.Combine(packages, "ultralytics", "__init__.py"), """
            import json
            import os
            import pathlib
            import shutil
            import sys
            import time

            __version__ = "0.0-test"
            MODE = os.environ.get("FAKE_MODE", "ok")
            TINY = pathlib.Path(__file__).resolve().parent.parent / "tiny.onnx"


            class _Trainer:
                def __init__(self, arguments):
                    self.save_dir = pathlib.Path(arguments["project"]) / arguments["name"]
                    self.epochs = arguments["epochs"]
                    self.device = arguments.get("device") or "cpu"
                    self.epoch = 0
                    self.metrics = {}
                    self.train_loader = [0, 1, 2]
                    self.tloss = None
                    self.best = self.save_dir / "weights" / "best.pt"
                    self.last = self.save_dir / "weights" / "last.pt"

                def label_loss_items(self, loss, prefix="train"):
                    return {f"{prefix}/box_loss": 1.5 / (self.epoch + 1)}


            class YOLO:
                def __init__(self, model):
                    self.model = model
                    self.callbacks = {}
                    self.trainer = None

                def add_callback(self, name, function):
                    self.callbacks.setdefault(name, []).append(function)

                def _fire(self, name):
                    for function in self.callbacks.get(name, []):
                        function(self.trainer)

                def train(self, **arguments):
                    print("Ultralytics (stand-in) training", arguments["data"])
                    if os.path.isfile(arguments["data"]):
                        print("yaml", json.dumps(pathlib.Path(arguments["data"]).read_text(encoding="utf-8")))
                    advanced = {k: arguments[k] for k in ("optimizer", "lr0", "cos_lr", "hsv_h", "fliplr") if k in arguments}
                    print("settings", json.dumps(advanced, sort_keys=True))
                    self.trainer = _Trainer(arguments)
                    self._fire("on_pretrain_routine_end")
                    for epoch in range(self.trainer.epochs):
                        self.trainer.epoch = epoch
                        self._fire("on_train_epoch_start")
                        for batch, _ in enumerate(self.trainer.train_loader, start=1):
                            # Like Ultralytics' own progress bar: \r, an ANSI "erase line", no newline - the next
                            # print (an event of the script) then lands on the same line.
                            sys.stdout.write(f"\r\x1b[K  {epoch + 1}/{self.trainer.epochs}  0G  1.8  640: 50% \u2501\u2501\u2501 {batch}/3 4.0s/it")
                            sys.stdout.flush()
                            self._fire("on_train_batch_end")
                        self._fire("on_train_epoch_end")
                        self.trainer.metrics = {"metrics/mAP50(B)": 0.2 * (epoch + 1), "metrics/mAP50-95(B)": 0.1 * (epoch + 1)}
                        self.trainer.best.parent.mkdir(parents=True, exist_ok=True)
                        self.trainer.best.write_text(f"epoch {epoch}")
                        self._fire("on_fit_epoch_end")
                        if MODE == "fail" and epoch == 1:
                            raise RuntimeError("CUDA out of memory (stand-in)")
                        if MODE == "slow":
                            time.sleep(60)
                    # Like Ultralytics' final_eval: best.pt validated once more, through the same callback.
                    self.trainer.epoch = self.trainer.epochs
                    self.trainer.metrics = {"metrics/mAP50(B)": 0.65, "metrics/mAP50-95(B)": 0.3}
                    self._fire("on_fit_epoch_end")

                def export(self, **arguments):
                    target = pathlib.Path(self.model).with_suffix(".onnx")
                    shutil.copyfile(TINY, target)
                    print(f"exported {target} opset={arguments['opset']} imgsz={arguments['imgsz']}")
                    return str(target)
            """);
        return new Dictionary<string, string> { ["PYTHONPATH"] = packages, ["FAKE_MODE"] = mode };
    }

    private static PythonInterpreter Python() =>
        new(PythonEnvironment.Executable!, PythonEnvironment.Executable!, [], "3", null, null);

    /// <summary>Collects the events (synchronously - Progress&lt;T&gt; would post them to the thread pool, out of order).</summary>
    private sealed class Events : IProgress<TrainingEvent>
    {
        public List<TrainingEvent> All { get; } = new();
        public Action<TrainingEvent>? OnEvent { get; init; }

        public void Report(TrainingEvent value)
        {
            lock (All)
            {
                All.Add(value);
            }
            OnEvent?.Invoke(value);
        }
    }

    private YoloTrainingOptions Options(int epochs = 3) => new()
    {
        DatasetFolder = Dataset(),
        OutputFolder = Path.Combine(_folder, "models"),
        RunName = "run",
        Epochs = epochs,
        ImageSize = 320,
        Device = TrainingDevice.Processor
    };

    [PythonFact]
    public async Task Training_ReportsProgress_AndExportsTheModel()
    {
        var events = new Events();

        TrainingResult result = await YoloTraining.TrainAsync(Python(), Options(), Path.Combine(_folder, "work"), events,
            CancellationToken.None, FakeUltralytics());

        Assert.True(result.Outcome == TrainingOutcome.Succeeded, result.Error);
        Assert.Equal(Path.Combine(_folder, "models", "run"), result.RunFolder);
        Assert.True(File.Exists(result.OnnxPath));
        Assert.EndsWith("best.onnx", result.OnnxPath);
        Assert.Equal("0.0-test", Assert.Single(events.All.OfType<TrainingVersion>()).Version);
        Assert.Equal(3, Assert.Single(events.All.OfType<TrainingStarted>()).Epochs);
        List<TrainingEpoch> epochs = events.All.OfType<TrainingEpoch>().ToList();
        Assert.Equal([1, 2, 3], epochs.Select(e => e.Epoch)); // the final validation is no fourth epoch
        Assert.Equal(0.65, Assert.Single(events.All.OfType<TrainingFinal>()).Metrics["metrics/mAP50(B)"], 6);
        Assert.Equal(0.6, epochs[^1].Metrics["metrics/mAP50(B)"], 6);
        Assert.Equal(0.5, epochs[^1].Metrics["train/box_loss"], 6);
        Assert.NotEmpty(events.All.OfType<TrainingBatch>());
        // The progress bar's escape codes are gone, and an event printed after it (same line) is still an event.
        Assert.Contains(events.All.OfType<TrainingLog>(), l => l.Line.StartsWith("  3/3  0G", StringComparison.Ordinal));
        Assert.DoesNotContain(events.All.OfType<TrainingLog>(), l => l.Line.Contains('\u001b') || l.Line.Contains("@@VISIONNODES@@"));
        Assert.Contains(events.All.OfType<TrainingLog>(), l => l.Line.Contains("opset=12 imgsz=320"));
        Assert.Equal(["path: '" + Path.Combine(_folder, "dataset") + "'", "train: images/train", "val: images/val", "names:", "  0: 'fire'"],
            YamlGiven(events));
    }

    /// <summary>The data.yaml the stand-in was given, without comments.</summary>
    private static string[] YamlGiven(Events events)
    {
        string line = Assert.Single(events.All.OfType<TrainingLog>(), l => l.Line.StartsWith("yaml ", StringComparison.Ordinal)).Line;
        return System.Text.Json.JsonSerializer.Deserialize<string>(line["yaml ".Length..])!
            .Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(l => !l.StartsWith('#')).ToArray();
    }

    /// <summary>"download" in a data.yaml is Python code that Ultralytics runs: it must not get there.</summary>
    [PythonFact]
    public async Task ADataYamlWithCode_GivesOnlyItsClassNames()
    {
        YoloTrainingOptions options = Options();
        File.WriteAllText(Path.Combine(options.DatasetFolder, "data.yaml"),
            "path: missing\ntrain: images/train\nval: images/val\nnames:\n  0: 'fire'\n  1: 'it''s smoke'\ndownload: print('code')\n");
        var events = new Events();

        TrainingResult result = await YoloTraining.TrainAsync(Python(), options, Path.Combine(_folder, "work"), events,
            CancellationToken.None, FakeUltralytics());

        Assert.True(result.Outcome == TrainingOutcome.Succeeded, result.Error);
        string[] yaml = YamlGiven(events);
        Assert.Contains("  1: 'it''s smoke'", yaml);
        Assert.DoesNotContain(yaml, l => l.Contains("download") || l.Contains("missing"));
    }

    [Theory]
    [InlineData("names: [fire, smoke]\n")]
    [InlineData("names:\n  0: fire\n")]
    [InlineData("names:\n  0: 'fire'\n  2: 'smoke'\n")]
    [InlineData("names:\ndownload: print('code')\n")]
    public void ADataYamlFromElsewhere_IsRefused(string yaml)
    {
        string dataset = Dataset();
        File.WriteAllText(Path.Combine(dataset, "data.yaml"), yaml);

        Assert.Contains("not written by a Dataset node", YoloTraining.CheckFolder(dataset));
    }

    /// <summary>"python -c" and "python -m" import from the working folder: it must not be the app's current one.</summary>
    [PythonFact]
    public async Task TheCheckAndPip_RunInANeutralFolder()
    {
        Dictionary<string, string> environment = FakeUltralytics();
        File.WriteAllText(Path.Combine(_folder, "fake-packages", "ultralytics", "__init__.py"), "import os\n__version__ = os.getcwd()\n");

        UltralyticsCheck check = await YoloTraining.CheckUltralyticsAsync(Python(), CancellationToken.None, environment);

        Assert.Equal(Programs.NeutralFolder, check.Version, ignoreCase: true);
        Assert.Equal(Programs.NeutralFolder, PythonPackages.PipStart(Python(), ["-m", "pip", "--version"]).WorkingDirectory);
    }

    [PythonFact]
    public async Task TheAdvancedSettings_ReachUltralytics_TheLearningRateOnlyWithAChosenOptimizer()
    {
        var automatic = new Events();
        await YoloTraining.TrainAsync(Python(), Options() with { LearningRate = 0.5 }, Path.Combine(_folder, "work"), automatic,
            CancellationToken.None, FakeUltralytics());
        // Ultralytics' own defaults; no lr0 with "auto" (it would ignore it and warn).
        Assert.Contains(automatic.All.OfType<TrainingLog>(), l =>
            l.Line == """settings {"cos_lr": false, "fliplr": 0.5, "hsv_h": 0.015, "optimizer": "auto"}""");

        var chosen = new Events();
        await YoloTraining.TrainAsync(Python(), Options() with
            {
                Optimizer = TrainingOptimizer.AdamW, LearningRate = 0.002, CosineLearningRate = true, HueShift = 0, FlipLeftRight = 0
            },
            Path.Combine(_folder, "work"), chosen, CancellationToken.None, FakeUltralytics());
        Assert.Contains(chosen.All.OfType<TrainingLog>(), l =>
            l.Line == """settings {"cos_lr": true, "fliplr": 0, "hsv_h": 0, "lr0": 0.002, "optimizer": "AdamW"}""");
    }

    [PythonFact]
    public async Task Classification_GivesUltralyticsTheFolder()
    {
        var events = new Events();
        string dataset = ClassFolders(["fire", "background"], ["fire", "background"]);

        TrainingResult result = await YoloTraining.TrainAsync(Python(), Options() with { DatasetFolder = dataset, Task = YoloTask.Classify },
            Path.Combine(_folder, "work"), events, CancellationToken.None, FakeUltralytics());

        Assert.True(result.Outcome == TrainingOutcome.Succeeded, result.Error);
        // Classification: the folder itself (its train / val class folders), not a data.yaml.
        Assert.Contains(events.All.OfType<TrainingLog>(), l => l.Line.EndsWith("training " + Path.GetFullPath(dataset), StringComparison.Ordinal));
    }

    [PythonFact]
    public async Task Cancelling_EndsPython_AndKeepsTheBestWeightsSoFar()
    {
        using var cancel = new CancellationTokenSource();
        var events = new Events { OnEvent = e => { if (e is TrainingEpoch) cancel.Cancel(); } };

        var watch = System.Diagnostics.Stopwatch.StartNew();
        TrainingResult result = await YoloTraining.TrainAsync(Python(), Options(), Path.Combine(_folder, "work"), events,
            cancel.Token, FakeUltralytics("slow"));

        Assert.Equal(TrainingOutcome.Cancelled, result.Outcome);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), "Python was not ended (an epoch of the stand-in takes 60 s).");
        Assert.Equal(Path.Combine(_folder, "models", "run", "weights", "best.pt"), result.Weights);
        Assert.Null(result.OnnxPath);
    }

    [PythonFact]
    public async Task AnErrorInTraining_IsReported_WithTheWeightsSoFar()
    {
        TrainingResult result = await YoloTraining.TrainAsync(Python(), Options(), Path.Combine(_folder, "work"), new Events(),
            CancellationToken.None, FakeUltralytics("fail"));

        Assert.Equal(TrainingOutcome.Failed, result.Outcome);
        Assert.Contains("CUDA out of memory (stand-in)", result.Error);
        Assert.NotNull(result.Weights);
    }

    [PythonFact]
    public async Task Export_TurnsWeightsIntoAnOnnxModel()
    {
        string weights = Path.Combine(_folder, "best.pt");
        File.WriteAllText(weights, "weights");

        TrainingResult result = await YoloTraining.ExportAsync(Python(), weights, 640, Path.Combine(_folder, "work"), new Events(),
            CancellationToken.None, FakeUltralytics());

        Assert.Equal(TrainingOutcome.Succeeded, result.Outcome);
        Assert.Equal(Path.Combine(_folder, "best.onnx"), result.OnnxPath);
    }

    [PythonFact]
    public async Task WithoutUltralytics_TheVersionIsNull_AndTrainingSaysHowToInstallIt()
    {
        var withFake = FakeUltralytics();
        UltralyticsCheck ready = await YoloTraining.CheckUltralyticsAsync(Python(), CancellationToken.None, withFake);
        Assert.Equal("0.0-test", ready.Version);
        // torch, matplotlib... are not installed in the tests' Python: not installed is not "broken".
        Assert.True(ready.Ready, string.Join("; ", ready.Broken.Select(b => $"{b.Module}: {b.Error}")));
        Assert.Null(YoloTraining.Advice(ready, Python()));

        // An empty PYTHONPATH and -I-free start: the real interpreter of the tests has no ultralytics.
        UltralyticsCheck missing = await YoloTraining.CheckUltralyticsAsync(Python(), CancellationToken.None);
        Assert.Null(missing.Version);
        Assert.StartsWith("ModuleNotFoundError", missing.ImportError);
        Assert.Contains("pip install ultralytics", YoloTraining.Advice(missing, Python()));
        TrainingResult result = await YoloTraining.TrainAsync(Python(), Options(), Path.Combine(_folder, "work"), new Events(),
            CancellationToken.None);
        Assert.Equal(TrainingOutcome.Failed, result.Outcome);
        Assert.Contains("pip install ultralytics", result.Error);
    }

    /// <summary>
    /// The case seen on a real machine: Ultralytics imports, but matplotlib - imported only once training starts -
    /// was built for NumPy 1.x under NumPy 2. The check must find it and give the command that fixes it.
    /// </summary>
    [PythonFact]
    public async Task APackageBuiltForAnotherNumPy_IsFound_WithTheCommandThatFixesIt()
    {
        Dictionary<string, string> environment = FakeUltralytics();
        string broken = Path.Combine(_folder, "broken-packages");
        Directory.CreateDirectory(Path.Combine(broken, "matplotlib"));
        File.WriteAllText(Path.Combine(broken, "matplotlib", "__init__.py"),
            "raise ImportError('numpy.core.multiarray failed to import')\n");
        environment["PYTHONPATH"] = broken + Path.PathSeparator + environment["PYTHONPATH"];

        UltralyticsCheck check = await YoloTraining.CheckUltralyticsAsync(Python(), CancellationToken.None, environment);

        Assert.Equal("0.0-test", check.Version);
        Assert.False(check.Ready);
        BrokenPackage package = Assert.Single(check.Broken); // pyplot and font_manager: one package
        Assert.Equal("matplotlib", package.Package);
        Assert.True(YoloTraining.IsNumPyMismatch(package.Error));
        string advice = YoloTraining.Advice(check, Python())!;
        Assert.Contains("NumPy", advice);
        Assert.Contains("-m pip install --upgrade matplotlib", advice);
    }

    /// <summary>The case seen on a real machine: pip's PyTorch for the processor only, next to an RTX 2080.</summary>
    [PythonFact]
    public async Task ThePyTorchBuild_IsRead_SoTheWindowCanSayTheCardIsNotUsed()
    {
        Dictionary<string, string> environment = FakeUltralytics();
        string fake = Path.Combine(_folder, "fake-torch");
        Directory.CreateDirectory(Path.Combine(fake, "torch"));
        File.WriteAllText(Path.Combine(fake, "torch", "__init__.py"), """
            import types
            __version__ = "2.5.1+cpu"
            version = types.SimpleNamespace(cuda=None)
            cuda = types.SimpleNamespace(is_available=lambda: False, get_device_name=lambda i: None)
            backends = types.SimpleNamespace()
            """);
        environment["PYTHONPATH"] = fake + Path.PathSeparator + environment["PYTHONPATH"];

        UltralyticsCheck check = await YoloTraining.CheckUltralyticsAsync(Python(), CancellationToken.None, environment);

        Assert.Equal(new TorchInfo("2.5.1+cpu", null, false, null, false), check.Torch);
        Assert.True(check.Ready);
    }

    [Fact]
    public void EventLines_AreParsed()
    {
        Assert.Equal(new TrainingBatch(2, 10, 5, 40),
            YoloTraining.Parse("""{"kind": "batch", "epoch": 2, "epochs": 10, "batch": 5, "batches": 40}""", out _));
        Assert.IsType<TrainingLog>(YoloTraining.Parse("""{"kind": "error", "message": "boom"}""", out string? error));
        Assert.Equal("boom", error);
        Assert.IsType<TrainingLog>(YoloTraining.Parse("not json {", out _));
    }
}
