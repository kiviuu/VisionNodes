using System.Globalization;
using VisionNodes.Core.Scripting;

namespace VisionNodes.Core.Settings;

/// <summary>
/// The limits of the app in one place - how much may run at once, how much memory and time Python code may take -
/// with ranges that follow the computer (<see cref="Workstation"/>). Tools > Settings changes them,
/// <see cref="AppLimitsStore"/> keeps them.
/// </summary>
/// <remarks>
/// <para>
/// Only what the user chose is stored; everything else is its DEFAULT ON THIS COMPUTER, computed anew at every start.
/// So moving the settings to a bigger computer keeps the choices and lets the rest grow with it. A stored value
/// outside the current range (a smaller computer, a hand-edited file) is used as the nearest end of the range.
/// </para>
/// <para>
/// Not here, deliberately: the limits that protect against hostile files and code (the Python worker's protocol, the
/// size of a .vnnodes pack, a model's input size, the number of ports). Raising them gains nothing a real pipeline
/// needs, and opens a door - they stay constants next to the code they protect.
/// </para>
/// <para>Immutable, so threads can share one: a change makes a new one (<see cref="With"/>).</para>
/// </remarks>
public sealed class AppLimits
{
    private const long MB = 1024 * 1024;

    public const string ComputingGroup = "Computing";
    public const string PythonGroup = "Python nodes";
    public const string WorkGroup = "Work";

    // ---- Computing ----

    public static Limit EditorNodesAtOnce { get; } = new("editorNodesAtOnce", ComputingGroup, "Nodes computed at once in the editor", "", 1,
        "Independent branches of the graph are computed at the same time. OpenCV already uses several threads inside many nodes, " +
        "so more is not always faster, and each running node holds its images in memory. The Profile tab changes it for this session.",
        w => (1, w.ProcessorCount, Math.Clamp(w.ProcessorCount / 2, 1, 8), Processors(w)));

    public static Limit BatchParallelism { get; } = new("batchParallelism", ComputingGroup, "Images processed at once (batch, sweep)", "", 1,
        "What the batch and sweep windows start with - each can change it for its run. Every image in progress holds its " +
        "intermediate results in memory.",
        w => (1, w.ProcessorCount, Math.Max(1, w.ProcessorCount / 2), Processors(w)));

    public static Limit OnnxModelsKept { get; } = new("onnxModelsKept", ComputingGroup, "ONNX models kept loaded", "", 1,
        "Loading a model takes up to a few seconds, so loaded models stay ready for the next evaluation; beyond this many, the one " +
        "used longest ago is dropped. A model takes from a few MB to a few hundred MB of memory.",
        w => (1, Math.Clamp((int)(w.MemoryMB / 2048), 2, 32), 4, $"up to one per 2 GB of memory ({Size(w.MemoryBytes)})"));

    // ---- Python nodes ----

    public static Limit PythonWorkers { get; } = new("pythonWorkers", PythonGroup, "Python processes at once", "", 1,
        "Python nodes computed at the same time, in the editor and in batch runs - each in its own process. A process holds a few " +
        "hundred MB even while it waits (numpy, scikit-image) and ends after two minutes without work.",
        w => (1, (int)Math.Max(1, Math.Min(w.ProcessorCount, w.MemoryMB / 512)), Math.Clamp(w.ProcessorCount / 2, 1, 4),
            $"up to the number of logical processors ({w.ProcessorCount}), at most one per 512 MB of memory"));

    public static Limit PythonMemory { get; } = new("pythonMemoryMB", PythonGroup, "Memory of one Python process", "MB", 256,
        "A process that needs more is stopped and its node shows the error. Every process running at the same time may use this much.",
        w => (256, (int)Math.Max(512, Down(w.MemoryMB / 2, 256)), (int)Math.Min(2048, Math.Max(512, Down(w.MemoryMB / 4, 256))),
            $"up to half of this computer's memory ({Size(w.MemoryBytes)})"));

    public static Limit PythonTimeout { get; } = new("pythonTimeoutSeconds", PythonGroup, "Time limit of one Python call", "s", 5,
        "Code that runs longer - an endless loop, or simply heavy work - is stopped. Raise it for slow algorithms on large images.",
        _ => (5, 3600, 30, "from 5 seconds to an hour"));

    public static Limit PythonOutput { get; } = new("pythonOutputMB", PythonGroup, "Results of one Python call", "MB", 64,
        "All images one call of a Python node returns, together. A runaway result must not fill the app's memory.",
        w => (64, (int)Math.Max(128, Down(w.MemoryMB / 4, 64)), 512, $"up to a quarter of this computer's memory ({Size(w.MemoryBytes)})"));

    public static Limit PythonWorkFolder { get; } = new("pythonWorkFolderMB", PythonGroup, "Temporary files of one Python call", "MB", 64,
        "What Python code may write into its temporary folder during one call (the folder is emptied after it). More, and the " +
        "process is stopped - code must not fill the disk.",
        w => w.FreeTempBytes is { } free
            ? (64, (int)Math.Clamp(Down(free / MB / 2, 64), 128, 65536), 1024,
                $"up to half of the free space on the drive with the temporary folder ({Size(free)} free), at most 64 GB")
            : (64, 8192, 1024, "the free space of the temporary folder's drive is unknown: up to 8 GB"));

    // ---- Work ----

    public static Limit SweepCombinations { get; } = new("sweepCombinations", WorkGroup, "Combinations in one parameter sweep", "", 100,
        "A sweep with more is refused before it starts: a typo in a range (0.001 as the step) must not start days of work.",
        _ => (100, 50000, 2000, "a guard against typos, not a memory limit"));

    public static Limit AutosaveSeconds { get; } = new("autosaveSeconds", WorkGroup, "Autosave every", "s", 10,
        "While the project has unsaved changes, a backup copy is written this often - at most this much work is lost when the app " +
        "ends unexpectedly.",
        _ => (10, 600, 30, "from 10 seconds to 10 minutes"));

    /// <summary>Every limit, in the window's order (grouped by <see cref="Limit.Group"/>).</summary>
    public static IReadOnlyList<Limit> All { get; } =
    [
        EditorNodesAtOnce, BatchParallelism, OnnxModelsKept,
        PythonWorkers, PythonMemory, PythonTimeout, PythonOutput, PythonWorkFolder,
        SweepCombinations, AutosaveSeconds
    ];

    private readonly Dictionary<string, int> _chosen;

    /// <param name="workstation">The computer the ranges are for.</param>
    /// <param name="chosen">The user's values by <see cref="Limit.Key"/>; unknown keys are dropped.</param>
    public AppLimits(Workstation workstation, IReadOnlyDictionary<string, int>? chosen = null)
    {
        ArgumentNullException.ThrowIfNull(workstation);
        Workstation = workstation;
        _chosen = (chosen ?? new Dictionary<string, int>())
            .Where(pair => Find(pair.Key) is not null)
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
    }

    public Workstation Workstation { get; }

    /// <summary>What the user chose (what the settings file keeps), by <see cref="Limit.Key"/>.</summary>
    public IReadOnlyDictionary<string, int> Chosen => _chosen;

    /// <summary>The value in force: the user's, kept inside the range - or the default on this computer.</summary>
    public int this[Limit limit]
    {
        get
        {
            LimitRange range = limit.RangeOn(Workstation);
            return _chosen.TryGetValue(limit.Key, out int value) ? Math.Clamp(value, range.Minimum, range.Maximum) : range.Default;
        }
    }

    public bool IsChosen(Limit limit) => _chosen.ContainsKey(limit.Key);

    /// <summary>A copy with <paramref name="limit"/> set to <paramref name="value"/>; null = back to the default.</summary>
    public AppLimits With(Limit limit, int? value)
    {
        var chosen = new Dictionary<string, int>(_chosen, StringComparer.Ordinal);
        if (value is { } v)
        {
            chosen[limit.Key] = v;
        }
        else
        {
            chosen.Remove(limit.Key);
        }
        return new AppLimits(Workstation, chosen);
    }

    public static Limit? Find(string key) => All.FirstOrDefault(limit => limit.Key == key);

    /// <summary>
    /// <paramref name="options"/> with the Python limits of these settings - the rest (sandbox, guard, start timeout)
    /// stays as it is: those are not the user's to loosen here.
    /// </summary>
    public PythonWorkerOptions ApplyTo(PythonWorkerOptions options) => options with
    {
        Timeout = TimeSpan.FromSeconds(this[PythonTimeout]),
        MemoryBytes = this[PythonMemory] * MB,
        MaxOutputBytes = this[PythonOutput] * MB,
        MaxWorkDirectoryBytes = this[PythonWorkFolder] * MB
    };

    /// <summary>
    /// A warning when all Python processes at their memory limit would take more than three quarters of the computer's
    /// memory - allowed (they rarely all use it), but the user should know where a slow computer comes from. Null otherwise.
    /// </summary>
    public string? PythonMemoryWarning
    {
        get
        {
            long total = this[PythonWorkers] * (long)this[PythonMemory] * MB;
            return total > Workstation.MemoryBytes / 4 * 3
                ? $"{this[PythonWorkers]} Python processes x {Size(this[PythonMemory] * MB)} = {Size(total)} - more than three " +
                  $"quarters of this computer's {Size(Workstation.MemoryBytes)}. If it slows down while Python nodes compute, lower one of them."
                : null;
        }
    }

    /// <summary>"512 MB", "1.5 GB", "32 GB" - sizes as the window shows them.</summary>
    public static string Size(long bytes) => bytes < 1024 * MB
        ? string.Create(CultureInfo.InvariantCulture, $"{bytes / MB} MB")
        : string.Create(CultureInfo.InvariantCulture, $"{bytes / (1024.0 * MB):0.#} GB");

    private static long Down(long value, long step) => value / step * step;

    private static string Processors(Workstation w) => $"up to the number of logical processors ({w.ProcessorCount})";
}
