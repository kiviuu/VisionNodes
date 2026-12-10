using System.Text.Json.Nodes;
using VisionNodes.Core.Help;
using VisionNodes.Core.IO;
using VisionNodes.Core.Scripting;
using VisionNodes.Core.Settings;
using VisionNodes.Core.Tests.Export;

namespace VisionNodes.Core.Tests.Settings;

/// <summary>Tools > Settings: ranges that follow the computer, the stored choices, and what the app's parts get.</summary>
public sealed class AppLimitsTests : IDisposable
{
    private const long GB = 1024L * 1024 * 1024;

    private static readonly Workstation Laptop = new(ProcessorCount: 4, MemoryBytes: 8 * GB, FreeTempBytes: 20 * GB);
    private static readonly Workstation BigWorkstation = new(ProcessorCount: 32, MemoryBytes: 128 * GB, FreeTempBytes: 2000 * GB);
    private static readonly Workstation Tiny = new(ProcessorCount: 1, MemoryBytes: GB / 2, FreeTempBytes: null);

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "visionnodes-tests", "limits-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Fact]
    public void TheDefaults_AreTheOnesTheAppHadBefore_OnAnOrdinaryComputer()
    {
        var limits = new AppLimits(new Workstation(ProcessorCount: 16, MemoryBytes: 32 * GB, FreeTempBytes: 500 * GB));

        // Settings must not change how an untouched installation behaves.
        PythonWorkerOptions options = limits.ApplyTo(new PythonWorkerOptions());
        Assert.Equal(new PythonWorkerOptions(), options);
        Assert.Equal(4, limits[AppLimits.PythonWorkers]);
        Assert.Equal(8, limits[AppLimits.EditorNodesAtOnce]);
        Assert.Equal(8, limits[AppLimits.BatchParallelism]);
        Assert.Equal(OnnxNetworks.DefaultMaxFiles, limits[AppLimits.OnnxModelsKept]);
        Assert.Equal(VisionNodes.Core.Batch.SweepPlan.DefaultMaxCombinations, limits[AppLimits.SweepCombinations]);
        Assert.Equal(30, limits[AppLimits.AutosaveSeconds]);
    }

    [Fact]
    public void TheRanges_FollowTheComputer()
    {
        LimitRange small = AppLimits.PythonMemory.RangeOn(Laptop);
        LimitRange big = AppLimits.PythonMemory.RangeOn(BigWorkstation);

        Assert.Equal(4096, small.Maximum);   // half of 8 GB
        Assert.Equal(65536, big.Maximum);    // half of 128 GB
        Assert.Equal(2048, small.Default);
        Assert.Contains("8 GB", small.Basis);
        Assert.Equal(4, AppLimits.BatchParallelism.RangeOn(Laptop).Maximum);
        Assert.Equal(32, AppLimits.BatchParallelism.RangeOn(BigWorkstation).Maximum);
        Assert.Equal(65536, AppLimits.PythonWorkFolder.RangeOn(BigWorkstation).Maximum); // capped, however big the disk
        Assert.Equal(10240, AppLimits.PythonWorkFolder.RangeOn(Laptop).Maximum);         // half of 20 GB free
    }

    [Fact]
    public void OnATinyComputer_EveryRange_IsStillARange_WithItsDefaultInside()
    {
        foreach (Workstation computer in new[] { Tiny, Laptop, BigWorkstation })
        {
            foreach (Limit limit in AppLimits.All)
            {
                LimitRange range = limit.RangeOn(computer);
                Assert.True(range.Minimum >= 1, $"{limit} on {computer}");
                Assert.InRange(range.Default, range.Minimum, range.Maximum);
                Assert.False(string.IsNullOrWhiteSpace(range.Basis));
            }
        }
        Assert.Equal(1, AppLimits.PythonWorkers.RangeOn(Tiny).Maximum);
        Assert.Equal(512, AppLimits.PythonMemory.RangeOn(Tiny).Default); // not 2 GB on a computer with half a GB
    }

    [Fact]
    public void AChosenValue_StaysInTheRangeOfTheComputerItRunsOn()
    {
        var chosen = new Dictionary<string, int> { ["pythonMemoryMB"] = 60000, ["batchParallelism"] = 0, ["noSuchLimit"] = 5 };

        var onLaptop = new AppLimits(Laptop, chosen);
        var onBig = new AppLimits(BigWorkstation, chosen);

        Assert.Equal(4096, onLaptop[AppLimits.PythonMemory]); // the nearest end of the range, not an error
        Assert.Equal(60000, onBig[AppLimits.PythonMemory]);
        Assert.Equal(1, onLaptop[AppLimits.BatchParallelism]);
        Assert.False(onLaptop.Chosen.ContainsKey("noSuchLimit"));
    }

    [Fact]
    public void With_SetsOrForgetsOne_AndLeavesTheOriginalAlone()
    {
        var limits = new AppLimits(Laptop);

        AppLimits changed = limits.With(AppLimits.PythonTimeout, 120);
        AppLimits back = changed.With(AppLimits.PythonTimeout, null);

        Assert.Equal(30, limits[AppLimits.PythonTimeout]);
        Assert.Equal(120, changed[AppLimits.PythonTimeout]);
        Assert.Equal(TimeSpan.FromMinutes(2), changed.ApplyTo(new PythonWorkerOptions()).Timeout);
        Assert.False(back.IsChosen(AppLimits.PythonTimeout));
    }

    [Fact]
    public void ApplyTo_ChangesOnlyTheLimits_NeverTheSandbox()
    {
        var limits = new AppLimits(Laptop, new Dictionary<string, int> { ["pythonMemoryMB"] = 1024 });
        var strict = new PythonWorkerOptions { UseSandbox = true, AuditGuard = true, StartTimeout = TimeSpan.FromSeconds(7) };

        PythonWorkerOptions applied = limits.ApplyTo(strict);

        Assert.Equal(1024L * 1024 * 1024, applied.MemoryBytes);
        Assert.True(applied.UseSandbox);
        Assert.True(applied.AuditGuard);
        Assert.Equal(TimeSpan.FromSeconds(7), applied.StartTimeout);
    }

    [Fact]
    public void ThePythonMemoryWarning_ComesWhenAllProcessesCouldTakeMostOfTheMemory()
    {
        var modest = new AppLimits(Laptop); // 2 processes x 2 GB of 8 GB

        AppLimits greedy = modest.With(AppLimits.PythonWorkers, 4).With(AppLimits.PythonMemory, 2048);

        Assert.Null(modest.PythonMemoryWarning);
        Assert.Contains("4 Python processes x 2 GB = 8 GB", greedy.PythonMemoryWarning);
    }

    [Fact]
    public void TheStore_KeepsOnlyTheChoices_AndReadsThemBack()
    {
        var store = new AppLimitsStore(new SettingsFile(_folder), Laptop);
        int changes = 0;
        store.Changed += (_, _) => changes++;

        Assert.Null(store.Update(store.Current.With(AppLimits.PythonWorkers, 3).With(AppLimits.AutosaveSeconds, 60)));

        Assert.Equal(1, changes);
        JsonObject file = JsonNode.Parse(File.ReadAllText(Path.Combine(_folder, SettingsFile.FileName)))!.AsObject();
        Assert.Equal(["pythonWorkers", "autosaveSeconds"], file[AppLimitsStore.Section]!.AsObject().Select(pair => pair.Key)); // no defaults
        var again = new AppLimitsStore(new SettingsFile(_folder), Laptop);
        Assert.Null(again.LoadProblem);
        Assert.Equal(3, again.Current[AppLimits.PythonWorkers]);
        Assert.Equal(60, again.Current[AppLimits.AutosaveSeconds]);
        Assert.False(again.Current.IsChosen(AppLimits.PythonMemory));
    }

    [Fact]
    public void TheStore_UsesWhatItCanOfAStrangeFile_AndTheDefaultsForABrokenOne()
    {
        Directory.CreateDirectory(_folder);
        string file = Path.Combine(_folder, SettingsFile.FileName);
        File.WriteAllText(file, """{ "Theme": "Dark", "Limits": { "pythonWorkers": 2, "pythonMemoryMB": "4096", "pythonTimeoutSeconds": 12.5, "autosaveSeconds": true, "futureLimit": 7 } }""");

        var lenient = new AppLimitsStore(new SettingsFile(_folder), Laptop);

        Assert.Null(lenient.LoadProblem);
        Assert.Equal(["pythonWorkers"], lenient.Current.Chosen.Keys);

        File.WriteAllText(file, "{ not json");
        var broken = new AppLimitsStore(new SettingsFile(_folder), Laptop);

        Assert.Contains("could not be read", broken.LoadProblem);
        Assert.Empty(broken.Current.Chosen);
    }

    [Fact]
    public void TheSettingsFile_KeepsTheOtherSections_WhenOneIsWritten()
    {
        Directory.CreateDirectory(_folder);
        string path = Path.Combine(_folder, SettingsFile.FileName);
        File.WriteAllText(path, """{ "Theme": "Dark" }"""); // the file as it was when it held only the theme
        var file = new SettingsFile(_folder);
        var store = new AppLimitsStore(file, Laptop);

        Assert.Null(store.LoadProblem);
        store.Update(store.Current.With(AppLimits.PythonWorkers, 3));
        file.Write("Theme", JsonValue.Create("Light"));

        JsonObject all = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        Assert.Equal("Light", all["Theme"]!.GetValue<string>());
        Assert.Equal(3, all["Limits"]!["pythonWorkers"]!.GetValue<int>());

        store.Update(store.Current.With(AppLimits.PythonWorkers, null)); // nothing chosen: the section goes
        Assert.False(JsonNode.Parse(File.ReadAllText(path))!.AsObject().ContainsKey("Limits"));
        Assert.Equal("Light", file.Read("Theme", out string? problem)!.GetValue<string>());
        Assert.Null(problem);
        Assert.False(File.Exists(path + ".tmp"));
    }

    [Fact]
    public void ABrokenSettingsFile_IsReplacedByTheNextWrite()
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, SettingsFile.FileName), "[1, 2");
        var file = new SettingsFile(_folder);

        Assert.Null(file.Read("Theme", out string? problem));
        Assert.Contains("could not be read", problem);
        file.Write("Theme", JsonValue.Create("Dark"));
        Assert.Equal("Dark", file.Read("Theme", out problem)!.GetValue<string>());
        Assert.Null(problem);
    }

    [Fact]
    public void EveryLimit_HasAUniqueKey_AndIsOnTheHelpPage()
    {
        Assert.Equal(AppLimits.All.Count, AppLimits.All.Select(limit => limit.Key).Distinct().Count());
        using Stream stream = typeof(HelpPage).Assembly.GetManifestResourceStream("VisionNodes.Help._settings.md")!;
        string help = new StreamReader(stream).ReadToEnd();
        foreach (Limit limit in AppLimits.All)
        {
            Assert.Contains($"**{limit.Name}**", help);
            Assert.Contains($"## {limit.Group}", help);
        }
        Assert.NotNull(HelpPage.Find(HelpPage.SettingsId));
    }

    [Fact]
    public void ThisComputer_IsKnown()
    {
        Workstation here = Workstation.Current();

        Assert.True(here.ProcessorCount >= 1);
        Assert.True(here.MemoryBytes >= 256L * 1024 * 1024, $"{here.MemoryBytes} bytes of memory");
    }

    [Fact]
    public void OnnxModelsKept_IsAtLeastOne()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => OnnxNetworks.MaxFiles = 0);
        Assert.True(OnnxNetworks.MaxFiles >= 1);
    }

    [PythonNodeFact]
    public void TheCheck_WithTheDefaultLimits_Works_AndSaysHowMuchItUsed()
    {
        using var runtime = ReadyRuntime();

        PythonLimitCheckResult result = runtime.CheckLimits(runtime.Options, CancellationToken.None);

        Assert.True(result.Passed, result.Summary);
        Assert.StartsWith("Works: Python started in", result.Summary);
        if (OperatingSystem.IsWindows())
        {
            Assert.InRange(result.MemoryUsed!.Value, 50L * 1024 * 1024, runtime.Options.MemoryBytes); // the Job's peak
            Assert.Contains($"of {runtime.Options.MemoryBytes / (1024 * 1024)} MB", result.Summary);
        }
    }

    [PythonNodeFact]
    public void TheCheck_FindsATimeLimitTooShort()
    {
        using var runtime = ReadyRuntime();

        PythonLimitCheckResult result = runtime.CheckLimits(runtime.Options with { Timeout = TimeSpan.FromMilliseconds(1) }, CancellationToken.None);

        Assert.False(result.Passed);
        Assert.Contains("Raise the time limit", result.Summary);
    }

    [PythonNodeFact]
    public void TheCheck_FindsAMemoryLimitTooLowForTheImage()
    {
        using var runtime = ReadyRuntime();

        // Enough to start numpy, not for float copies of a 2000 x 2000 colour image (48 MB each).
        PythonLimitCheckResult result = runtime.CheckLimits(runtime.Options with { MemoryBytes = 150L * 1024 * 1024 }, CancellationToken.None);

        Assert.False(result.Passed);
        Assert.Contains("raise the memory limit", result.Summary);
    }

    [Fact]
    public void TheCheck_WithoutPython_SaysWhatIsMissing()
    {
        using var runtime = new PythonRuntime(_folder);

        PythonLimitCheckResult result = runtime.CheckLimits(runtime.Options, CancellationToken.None);

        Assert.False(result.Passed);
        Assert.Equal(runtime.NotReadyReason, result.Summary);
    }

    private PythonRuntime ReadyRuntime()
    {
        var runtime = new PythonRuntime(_folder);
        runtime.AcknowledgeRisks();
        runtime.UseInterpreter(PythonEnvironment.NodeExecutable!);
        return runtime;
    }

    [PythonNodeFact]
    public void NewPythonLimits_EndTheWorkersStartedWithTheOldOnes()
    {
        using var runtime = new PythonRuntime(_folder);
        runtime.AcknowledgeRisks();
        runtime.UseInterpreter(PythonEnvironment.NodeExecutable!);
        PythonWorkerPool.Lease busy = runtime.Rent(CancellationToken.None);
        PythonWorker old = busy.Worker;

        runtime.ChangeLimits(runtime.Options with { Timeout = TimeSpan.FromSeconds(90) }, maxWorkers: 2);

        using (PythonWorkerPool.Lease fresh = runtime.Rent(CancellationToken.None))
        {
            Assert.NotSame(old, fresh.Worker); // a new pool, a new process with the new limits
        }
        Assert.True(old.IsAlive);              // a running call is not cut short...
        busy.Dispose();
        Assert.False(old.IsAlive);             // ...but its process ends when it comes back
        Assert.Equal(TimeSpan.FromSeconds(90), runtime.Options.Timeout);
    }
}
