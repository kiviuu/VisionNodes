using System.Text.Json;

namespace VisionNodes.Core.Scripting;

/// <summary>What the user set up for Python nodes, stored in their profile.</summary>
/// <param name="InterpreterPath">The python executable the user chose (a venv's or an installation's), or null.</param>
/// <param name="RisksAcknowledgedAt">When the user confirmed the security notice - of version <paramref name="NoticeVersion"/>.</param>
/// <param name="NoticeVersion">The notice the user confirmed; a newer one (<see cref="PythonRuntime.NoticeVersion"/>) is shown again.</param>
public sealed record PythonSettings(string? InterpreterPath = null, DateTime? RisksAcknowledgedAt = null, int NoticeVersion = 0);

/// <summary>
/// Everything Python nodes need from the outside, in one place for the whole app: the user's settings (interpreter,
/// the confirmed security notice), the list of approved code (<see cref="PythonCodeTrust"/>) and the workers
/// (<see cref="PythonWorkerPool"/>). The settings window changes it; nodes and batch runs use it.
/// </summary>
/// <remarks>
/// <para>
/// Python nodes run only when everything is in place - see <see cref="NotReadyReason"/>: the user confirmed the notice
/// about the risks, chose an interpreter, and that interpreter has numpy. Nothing is assumed: no Python is searched
/// for on PATH, so code never runs in an interpreter the user did not pick.
/// </para>
/// <para>
/// Files: python-settings.json and trusted-python-code.json in the given folder (the app's per-user folder). Writes go
/// through a temporary file (one step, never half a file). A damaged settings file means "nothing set up".
/// </para>
/// <para>Thread-safe: the settings window changes it on one thread while evaluations read it on others.</para>
/// </remarks>
public sealed class PythonRuntime : IDisposable
{
    /// <summary>
    /// The version of the security notice. Raise it when the notice says something materially new (a weaker layer, a
    /// new risk): everyone sees it again before Python nodes run.
    /// </summary>
    public const int NoticeVersion = 1;

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly string _settingsFile;
    private volatile PythonWorkerOptions _options; // replaced as a whole (ChangeLimits), read without the lock
    private int _maxWorkers;
    private readonly object _gate = new();
    private PythonWorkerPool? _pool;
    private bool _disposed;

    // FindMissingModulesAsync: one check at a time (many nodes ask at once when a project opens), and what is known,
    // for the interpreter it was learned from - a new interpreter (also the same one examined again after "pip
    // install": Recheck makes a new PythonInterpreter) starts with nothing known.
    private readonly SemaphoreSlim _moduleCheck = new(1, 1);
    private readonly Dictionary<string, bool> _moduleFound = new(StringComparer.Ordinal);
    private PythonInterpreter? _modulesOf;

    /// <param name="folder">The per-user folder for the settings and the list of approved code.</param>
    /// <param name="options">Limits of every worker; null = the defaults.</param>
    /// <param name="maxWorkers">0 = the pool's default.</param>
    public PythonRuntime(string folder, PythonWorkerOptions? options = null, int maxWorkers = 0)
    {
        _settingsFile = Path.Combine(folder, "python-settings.json");
        _options = options ?? new PythonWorkerOptions();
        _maxWorkers = maxWorkers;
        Trust = new PythonCodeTrust(Path.Combine(folder, "trusted-python-code.json"));
        Settings = LoadSettings(_settingsFile, out string? problem);
        SettingsProblem = problem;
    }

    /// <summary>The settings changed (interpreter, notice, sandbox): the settings window and the nodes refresh.</summary>
    public event EventHandler? Changed;

    /// <summary>The list of approved code.</summary>
    public PythonCodeTrust Trust { get; }

    public PythonSettings Settings { get; private set; }

    /// <summary>Why the stored settings could not be read (they are then empty), or null.</summary>
    public string? SettingsProblem { get; }

    /// <summary>The examined interpreter (after <see cref="Initialize"/> or <see cref="UseInterpreter"/>), or null.</summary>
    public PythonInterpreter? Interpreter { get; private set; }

    /// <summary>Why the chosen interpreter cannot be used (it does not start, is too old), or null.</summary>
    public string? InterpreterError { get; private set; }

    /// <summary>The user confirmed the CURRENT security notice.</summary>
    public bool RisksAcknowledged => Settings.RisksAcknowledgedAt is not null && Settings.NoticeVersion >= NoticeVersion;

    /// <summary>The limits every worker gets.</summary>
    public PythonWorkerOptions Options => _options;

    /// <summary>Why Python nodes cannot run now - the first missing step, as the user should read it - or null when they can.</summary>
    public string? NotReadyReason
    {
        get
        {
            if (!RisksAcknowledged)
            {
                return "Python nodes are not set up: open Tools > Python nodes, read the notice about the risks and confirm it.";
            }
            if (Settings.InterpreterPath is null)
            {
                return "No Python interpreter is chosen: pick one in Tools > Python nodes.";
            }
            if (InterpreterError is not null)
            {
                return InterpreterError;
            }
            if (Interpreter is null)
            {
                return "The Python interpreter has not been checked yet.";
            }
            return Interpreter.Problem;
        }
    }

    /// <summary>The system sandbox workers get with the current interpreter (and why it is not the strongest), or null without one.</summary>
    public (PythonSandboxKind Kind, string? Warning)? Sandbox =>
        Interpreter is { } interpreter ? PythonWorker.SandboxFor(interpreter, _options) : null;

    /// <summary>
    /// Examines the stored interpreter (a few seconds: Python imports numpy). Called once, on a background thread, at
    /// start; a failure is kept in <see cref="InterpreterError"/>, not thrown.
    /// </summary>
    public void Initialize()
    {
        if (Settings.InterpreterPath is { } path)
        {
            Examine(path);
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>The user confirmed the notice about the risks (the current version). Saved at once.</summary>
    public void AcknowledgeRisks()
    {
        Update(Settings with { RisksAcknowledgedAt = DateTime.UtcNow, NoticeVersion = NoticeVersion });
    }

    /// <summary>
    /// Examines the interpreter and, when it is a working Python, makes it THE interpreter of Python nodes (saved;
    /// workers of the previous one end). Missing numpy does not stop it: the window shows the pip command.
    /// </summary>
    /// <exception cref="InvalidOperationException">Not a working Python 3.8+; nothing changes.</exception>
    public PythonInterpreter UseInterpreter(string path)
    {
        PythonInterpreter interpreter = PythonInterpreter.Probe(path); // throws before anything changes
        lock (_gate)
        {
            ReplacePool(interpreter);
            Interpreter = interpreter;
            InterpreterError = null;
        }
        Update(Settings with { InterpreterPath = path });
        return interpreter;
    }

    /// <summary>Examines the current interpreter again (after "pip install").</summary>
    public void Recheck()
    {
        if (Settings.InterpreterPath is { } path)
        {
            Examine(path);
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>No interpreter any more: Python nodes stop running until one is chosen.</summary>
    public void ForgetInterpreter()
    {
        lock (_gate)
        {
            ReplacePool(null);
            Interpreter = null;
            InterpreterError = null;
        }
        Update(Settings with { InterpreterPath = null });
    }

    /// <summary>
    /// Windows: lets the AppContainer sandbox read the interpreter's folders (see <see cref="WindowsAppContainer.Grant"/>);
    /// workers started from now on run in it.
    /// </summary>
    /// <exception cref="UnauthorizedAccessException">The user may not change the permissions of the folders.</exception>
    public void AllowAppContainer()
    {
        if (OperatingSystem.IsWindows() && Interpreter is { } interpreter)
        {
            WindowsAppContainer.Grant(interpreter);
            SandboxChanged();
        }
    }

    /// <summary>Windows: removes the AppContainer's permissions again; workers fall back to Low Integrity Level.</summary>
    public void WithdrawAppContainer()
    {
        if (OperatingSystem.IsWindows() && Interpreter is { } interpreter)
        {
            WindowsAppContainer.Revoke(interpreter);
            SandboxChanged();
        }
    }

    /// <summary>A worker for one call of a Python node.</summary>
    /// <exception cref="InvalidOperationException">Python nodes are not ready (<see cref="NotReadyReason"/>) or Python did not start.</exception>
    /// <exception cref="OperationCanceledException">Cancelled.</exception>
    public PythonWorkerPool.Lease Rent(CancellationToken cancellationToken)
    {
        PythonWorkerPool pool;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (NotReadyReason is { } reason)
            {
                throw new InvalidOperationException(reason);
            }
            pool = _pool ??= new PythonWorkerPool(Interpreter!, _options, _maxWorkers);
        }
        return pool.Rent(cancellationToken);
    }

    /// <summary>
    /// New limits for the workers (Tools > Settings). Workers started from now on get them; idle ones end now, busy ones
    /// when their call ends - a running process keeps the limits it was started with (its memory limit is the Job's or
    /// setrlimit's, set at its start).
    /// </summary>
    /// <param name="maxWorkers">0 = the pool's default.</param>
    public void ChangeLimits(PythonWorkerOptions options, int maxWorkers)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfNegative(maxWorkers);
        lock (_gate)
        {
            if (options == _options && maxWorkers == _maxWorkers)
            {
                return; // nothing for Python changed: the warm workers stay
            }
            _options = options;
            _maxWorkers = maxWorkers;
            // A new pool on the next call: MaxWorkers of a pool is fixed. The old one ends its idle workers now; busy ones
            // come back to it and end (a disposed pool keeps none).
            _pool?.Dispose();
            _pool = null;
        }
    }

    /// <summary>
    /// Tools > Settings, "Check": one process with <paramref name="options"/> (the limits not saved yet) and one ordinary
    /// call - see <see cref="PythonLimitCheck"/>. Not ready (no interpreter, notice not confirmed): a failed result saying why.
    /// </summary>
    /// <exception cref="OperationCanceledException">Cancelled.</exception>
    public PythonLimitCheckResult CheckLimits(PythonWorkerOptions options, CancellationToken cancellationToken)
    {
        PythonInterpreter? interpreter;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (NotReadyReason is { } reason)
            {
                return new PythonLimitCheckResult(false, reason);
            }
            interpreter = Interpreter!;
        }
        return PythonLimitCheck.Run(interpreter, options, cancellationToken);
    }

    /// <summary>Workers started with the old isolation must not serve another call.</summary>
    private void SandboxChanged()
    {
        lock (_gate)
        {
            _pool?.Clear();
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void Examine(string path)
    {
        PythonInterpreter? interpreter = null;
        string? error = null;
        try
        {
            interpreter = PythonInterpreter.Probe(path);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            error = $"The Python interpreter '{path}' cannot be used: {ex.Message}";
        }
        lock (_gate)
        {
            ReplacePool(interpreter);
            Interpreter = interpreter;
            InterpreterError = error;
        }
    }

    /// <summary>Under the lock. The pool is created on first use (a worker costs memory; most sessions use none).</summary>
    private void ReplacePool(PythonInterpreter? interpreter)
    {
        if (_pool is not null && _pool.Interpreter != interpreter)
        {
            _pool.Dispose();
            _pool = null;
        }
    }

    private void Update(PythonSettings settings)
    {
        lock (_gate)
        {
            Settings = settings;
            SaveSettings(_settingsFile, settings);
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private static PythonSettings LoadSettings(string file, out string? problem)
    {
        problem = null;
        if (!File.Exists(file))
        {
            return new PythonSettings();
        }
        try
        {
            return JsonSerializer.Deserialize<PythonSettings>(File.ReadAllText(file), Json) ?? new PythonSettings();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            // The safe direction: nothing confirmed, no interpreter - the user sets it up again.
            problem = $"The settings of Python nodes ({file}) could not be read: {ex.Message}. They have to be set up again.";
            return new PythonSettings();
        }
    }

    private static void SaveSettings(string file, PythonSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        string temporary = file + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(settings, Json));
        File.Move(temporary, file, overwrite: true);
    }

    /// <summary>
    /// Which of <paramref name="modules"/> (top-level names a node's code imports - see <see cref="PythonImports"/>) the
    /// interpreter does not have. A module is asked about once per interpreter: the answers are kept, so opening a
    /// project with many Python nodes starts Python once, not once per node. Empty when no interpreter is chosen or it
    /// did not answer: then there is nothing reliable to say (the node's own error after a run still explains it).
    /// </summary>
    public async Task<IReadOnlyList<string>> FindMissingModulesAsync(IReadOnlyCollection<string> modules,
        CancellationToken cancellationToken = default)
    {
        if (modules.Count == 0 || Interpreter is not { } interpreter)
        {
            return [];
        }
        await _moduleCheck.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!ReferenceEquals(_modulesOf, interpreter))
            {
                _moduleFound.Clear();
                _modulesOf = interpreter;
            }
            List<string> unknown = modules.Where(m => PythonImports.IsModuleName(m) && !_moduleFound.ContainsKey(m))
                .Distinct(StringComparer.Ordinal).ToList();
            if (unknown.Count > 0)
            {
                // A process start: on a thread-pool thread, not on the caller's (the UI's).
                IReadOnlyList<string> missing = await Task.Run(() => interpreter.FindMissingModules(unknown), cancellationToken)
                    .ConfigureAwait(false);
                foreach (string module in unknown)
                {
                    _moduleFound[module] = !missing.Contains(module, StringComparer.Ordinal);
                }
            }
            return modules.Where(m => _moduleFound.TryGetValue(m, out bool found) && !found).Distinct(StringComparer.Ordinal).ToList();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            return []; // not kept: the next call asks again
        }
        finally
        {
            _moduleCheck.Release();
        }
    }

    /// <summary>Ends the idle workers; busy ones end when their call returns. Called when the app closes.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _pool?.Dispose();
            _pool = null;
        }
    }
}
