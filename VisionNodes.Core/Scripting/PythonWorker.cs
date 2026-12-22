using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenCvSharp;

namespace VisionNodes.Core.Scripting;

/// <summary>The kind of data on a Python node's port, as the user declares it in the signature.</summary>
public enum PythonPortType
{
    Image,
    Gray,
    Mask,
    Labels,
    Number
}

/// <summary>The operating system's isolation a worker runs in (L6), from strongest to none.</summary>
public enum PythonSandboxKind
{
    /// <summary>No system sandbox: only the process, the limits and the audit hook protect.</summary>
    None,

    /// <summary>Windows Low Integrity Level: the system refuses writes to the user's files and registry.</summary>
    LowIntegrity,

    /// <summary>Windows AppContainer: no network, no access to anything not shared with the sandbox.</summary>
    AppContainer,

    /// <summary>Linux bubblewrap: no network, the user's home hidden, the system read-only.</summary>
    Bubblewrap,

    /// <summary>macOS sandbox-exec: no network, writes only into the worker's folder.</summary>
    MacSandbox
}

/// <summary>A port of a Python node: the parameter (or result) name in the user's code and its kind.</summary>
/// <param name="Optional">An input that may stay unconnected ("mask: Mask?"): the code then gets None there.</param>
public sealed record PythonPort(string Name, PythonPortType Type, bool Optional = false);

/// <summary>Limits of one worker. Defaults: generous for image processing, small enough to protect the computer.</summary>
public sealed record PythonWorkerOptions
{
    /// <summary>One call of the user's code longer than this: the worker is killed.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Use the strongest system sandbox available (L6). False only to diagnose or test the other layers.</summary>
    public bool UseSandbox { get; init; } = true;

    /// <summary>
    /// The audit hook in Python (L5). False ONLY in tests that check the system sandbox on its own - set by the app's
    /// code, never by a project or the user's code.
    /// </summary>
    public bool AuditGuard { get; init; } = true;

    /// <summary>Starting Python and importing numpy / scikit-image.</summary>
    public TimeSpan StartTimeout { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Memory of the worker process (Windows: Job Object; Linux: setrlimit; macOS, which ignores setrlimit: the app
    /// watches it every half second during a call and stops the worker above it).
    /// </summary>
    public long MemoryBytes { get; init; } = 2L * 1024 * 1024 * 1024;

    /// <summary>All outputs of one call together - a runaway result must not fill the app's memory.</summary>
    public long MaxOutputBytes { get; init; } = 512L * 1024 * 1024;

    /// <summary>
    /// The worker's temp folder (the only place it may write) during one call: more, and the worker is killed - code
    /// must not fill the disk within its time limit. The folder is emptied after every call.
    /// </summary>
    public long MaxWorkDirectoryBytes { get; init; } = 1024L * 1024 * 1024;
}

/// <summary>The user's code failed (an exception in Python) - an ordinary node error, the worker is still fine.</summary>
public sealed class PythonCodeException(string message, string traceback, string printed) : Exception(message)
{
    /// <summary>The user's part of the traceback (the worker's own frames are left out).</summary>
    public string PythonTraceback { get; } = traceback;

    /// <summary>What the code printed before it failed.</summary>
    public string Printed { get; } = printed;
}

/// <summary>What one call returned: per output a Mat (the caller owns it), a double, or null; and what was printed.</summary>
public sealed record PythonCallResult(IReadOnlyList<object?> Outputs, string Printed);

/// <summary>
/// One Python process that runs node code on request (see PythonWorkerScript for the Python side and the protocol).
/// </summary>
/// <remarks>
/// <para>
/// Isolation, from the app's side: a separate process (a crash or a memory blow-up there is not the app's); an empty
/// temp folder as its working directory, home and cache (nothing lands in the user's folders by accident); a minimal
/// environment; a Job Object on Windows (memory limit, no child processes, killed with the app); a timeout and
/// cancellation that KILL the process - Python code cannot be interrupted safely any other way.
/// </para>
/// <para>
/// The answers are read as untrusted input: size limits before anything is allocated, only the array types and shapes
/// a node can use. A worker that breaks the protocol is killed, never trusted again.
/// </para>
/// <para>Not thread-safe: one call at a time (a pool hands out workers, one per running evaluation).</para>
/// </remarks>
public sealed class PythonWorker : IDisposable
{
    private const int MaxHeaderBytes = 16 * 1024 * 1024;

    private readonly WorkerProcess _process;
    private readonly WindowsJob? _job;
    private readonly Stream _input, _output;
    private readonly PythonWorkerOptions _options;
    private readonly StringBuilder _stderr = new();
    private bool _broken;
    private volatile string? _killReason; // why the app killed the worker, for the error message

    private PythonWorker(WorkerProcess process, WindowsJob? job, string workDirectory, PythonWorkerOptions options)
    {
        _process = process;
        _job = job;
        WorkDirectory = workDirectory;
        _options = options;
        _input = process.Input;
        _output = process.Output;
        _ = Task.Run(KeepStderrAsync); // stderr must be drained, or a chatty worker blocks on a full pipe
    }

    /// <summary>The worker's own temp folder: its working directory, the only place its code may write.</summary>
    public string WorkDirectory { get; }

    public string PythonVersion { get; private set; } = "";

    public string? NumpyVersion { get; private set; }

    public string? ScikitImageVersion { get; private set; }

    /// <summary>The system sandbox the worker runs in.</summary>
    public PythonSandboxKind Sandbox { get; private set; }

    /// <summary>Why the worker runs with weaker (or no) system isolation than possible, or null.</summary>
    public string? SandboxWarning { get; private set; }

    /// <summary>
    /// The memory the worker used: Windows - the most so far (the Job's peak, what the limit counts); macOS - now (its
    /// footprint, what the app's watch counts); Linux without bubblewrap - now (resident). Null where it cannot be read
    /// for Python itself (under bubblewrap the started process is bubblewrap's, not Python's).
    /// </summary>
    public long? MemoryUsed => _job is not null
        ? _job.PeakProcessMemory
        : Sandbox == PythonSandboxKind.Bubblewrap ? null : _process.MemoryInUse;

    /// <summary>False after a crash, a timeout, a cancellation or a broken answer: the pool throws it away.</summary>
    public bool IsAlive => !_broken && !_process.HasExited;

    /// <summary>Starts a worker and waits until Python reports it is ready (numpy imported, guard installed).</summary>
    /// <exception cref="OperationCanceledException">Cancelled while Python started; the process was killed.</exception>
    public static PythonWorker Start(PythonInterpreter interpreter, PythonWorkerOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        options ??= new PythonWorkerOptions();
        if (OperatingSystem.IsWindows() && options.UseSandbox && WindowsAppContainer.IsPartlyGranted(interpreter))
        {
            throw new InvalidOperationException(PartlyGranted);
        }
        string work = Path.Combine(Path.GetTempPath(), "VisionNodes", "python", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);

        // -I: isolated (no PYTHON* variables, no user site-packages, no current folder on sys.path); -B: no .pyc files.
        // Only a stub is on the command line; it reads the worker script from stdin.
        string[] arguments = ["-I", "-B", "-X", "utf8", "-c", PythonWorkerScript.Stub, "--workdir", work,
            "--parent", Environment.ProcessId.ToString(), "--memory-mb", (options.MemoryBytes / (1024 * 1024)).ToString(),
            "--site", string.Join(Path.PathSeparator, interpreter.ExtraSitePackages), "--guard", options.AuditGuard ? "1" : "0"];
        (PythonSandboxKind sandbox, string? warning) = ChooseSandbox(interpreter, options, work);
        string executable = interpreter.Executable;
        if (sandbox == PythonSandboxKind.Bubblewrap)
        {
            // Inside its own PID namespace the worker's parent is bubblewrap's init, never the app: the parent check
            // of the watchdog is off - --die-with-parent ends the worker with the app instead.
            arguments[Array.IndexOf(arguments, "--parent") + 1] = "0";
            (executable, List<string> wrapped) = UnixSandbox.WrapInBubblewrap(UnixSandbox.BubblewrapPath!, executable, arguments, work, interpreter);
            arguments = [.. wrapped];
        }
        else if (sandbox == PythonSandboxKind.MacSandbox)
        {
            (executable, List<string> wrapped) = UnixSandbox.WrapInMacSandbox(executable, arguments, work, interpreter);
            arguments = [.. wrapped];
        }

        // A minimal environment: what Python itself needs, and every "home" / "temp" / "cache" pointing at the
        // worker's folder - libraries that write caches or settings write there, not into the user's profile.
        var environment = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string name in new[] { "SYSTEMROOT", "WINDIR", "LANG", "LC_ALL", "LD_LIBRARY_PATH", "DYLD_LIBRARY_PATH" })
        {
            if (Environment.GetEnvironmentVariable(name) is { } value)
            {
                environment[name] = value;
            }
        }
        foreach (string name in new[] { "TEMP", "TMP", "TMPDIR", "HOME", "USERPROFILE", "APPDATA", "LOCALAPPDATA", "XDG_CACHE_HOME",
                     "XDG_CONFIG_HOME", "XDG_DATA_HOME", "MPLCONFIGDIR" })
        {
            environment[name] = work;
        }
        // Math libraries (OpenBLAS under SciPy, OpenMP) start a buffer and a thread per CPU core: with several workers
        // in parallel that overloads the CPU and the memory limit. A few threads per worker are plenty.
        string threads = Math.Clamp(Environment.ProcessorCount / 4, 1, 4).ToString();
        foreach (string name in new[] { "OPENBLAS_NUM_THREADS", "OMP_NUM_THREADS", "MKL_NUM_THREADS", "NUMEXPR_NUM_THREADS" })
        {
            environment[name] = threads;
        }

        WindowsJob? job = OperatingSystem.IsWindows() ? new WindowsJob(options.MemoryBytes) : null;
        WorkerProcess process;
        try
        {
            process = WorkerProcess.Start(executable, arguments, work, environment, job, sandbox);
        }
        catch
        {
            job?.Dispose();
            TryDelete(work);
            throw;
        }
        var worker = new PythonWorker(process, job, work, options) { Sandbox = sandbox, SandboxWarning = warning };
        try
        {
            byte[] script = Encoding.UTF8.GetBytes(PythonWorkerScript.Code);
            byte[] length = new byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(length, (uint)script.Length);
            worker.Write(() =>
            {
                worker._input.Write(length);
                worker._input.Write(script);
                worker._input.Flush();
            });
            JsonObject ready = worker.ReadHeader(options.StartTimeout, cancellationToken, out _);
            worker.PythonVersion = ready["python"]?.GetValue<string>() ?? "";
            worker.NumpyVersion = ready["numpy"]?.GetValue<string>();
            worker.ScikitImageVersion = ready["skimage"]?.GetValue<string>();
            return worker;
        }
        catch
        {
            worker.Dispose();
            throw;
        }
    }

    /// <summary>The system sandbox, with the worker's folder prepared for it (its permissions or its label).</summary>
    private static (PythonSandboxKind Kind, string? Warning) ChooseSandbox(PythonInterpreter interpreter, PythonWorkerOptions options,
        string work)
    {
        (PythonSandboxKind kind, string? warning) = SandboxFor(interpreter, options);
        if (OperatingSystem.IsWindows())
        {
            if (kind == PythonSandboxKind.AppContainer)
            {
                WindowsAppContainer.GrantWorkDirectory(work);
            }
            else if (kind == PythonSandboxKind.LowIntegrity)
            {
                WindowsSandbox.LabelLowIntegrity(work);
            }
        }
        return (kind, warning);
    }

    /// <summary>No worker starts then (<see cref="WindowsAppContainer.IsPartlyGranted"/>): never without a sandbox instead.</summary>
    private const string PartlyGranted =
        "The AppContainer sandbox is allowed for a part of this Python's folders only (a new virtual environment of an allowed " +
        "Python, for example), and Python nodes cannot run like that. Open Tools > Python nodes and press Allow the AppContainer.";

    /// <summary>
    /// The strongest system sandbox a worker of this interpreter gets here - and, when it is weaker than possible, why
    /// (for the warning in the app). Changes nothing: the settings window shows it before any worker runs.
    /// </summary>
    public static (PythonSandboxKind Kind, string? Warning) SandboxFor(PythonInterpreter interpreter, PythonWorkerOptions? options = null)
    {
        if (options is { UseSandbox: false })
        {
            return (PythonSandboxKind.None, "The system sandbox is switched off.");
        }
        if (OperatingSystem.IsWindows())
        {
            if (WindowsAppContainer.IsGranted(interpreter))
            {
                return (PythonSandboxKind.AppContainer, null);
            }
            if (WindowsAppContainer.IsPartlyGranted(interpreter))
            {
                return (PythonSandboxKind.None, PartlyGranted);
            }
            return (PythonSandboxKind.LowIntegrity,
                "Windows blocks writes to your files, but not reading them or the network (only the Python guard does): " +
                "allow the AppContainer sandbox for this Python to close that too.");
        }
        if (UnixSandbox.BubblewrapPath is not null)
        {
            return (PythonSandboxKind.Bubblewrap, null);
        }
        if (UnixSandbox.MacSandboxAvailable)
        {
            return (PythonSandboxKind.MacSandbox, null);
        }
        return (PythonSandboxKind.None, OperatingSystem.IsLinux()
            ? "No system sandbox: install bubblewrap (bwrap) - and allow unprivileged user namespaces - to isolate Python nodes. " +
              "Until then only the worker process, its limits and the Python guard protect."
            : "No system sandbox is available on this system: only the worker process, its limits and the Python guard protect.");
    }

    /// <summary>Runs the code's process() with these inputs and converts its results to the declared outputs.</summary>
    /// <param name="inputs">Per input: a Mat (sent as it is, borrowed), a double, or null.</param>
    /// <param name="rgb">Colour images reach the code as RGB(A) - scikit-image's order - and come back as BGR(A).</param>
    /// <exception cref="PythonCodeException">The code raised an exception; the worker stays usable.</exception>
    /// <exception cref="TimeoutException">The call took longer than the timeout; the worker was killed.</exception>
    /// <exception cref="OperationCanceledException">Cancelled; the worker was killed.</exception>
    /// <exception cref="InvalidOperationException">The worker died or broke the protocol; it was killed.</exception>
    /// <param name="timeout">This call's time limit (a node's own setting); null = the worker's <see cref="PythonWorkerOptions.Timeout"/>.</param>
    /// <param name="variables">
    /// The code's module variables to set before process() runs (the panel's values, see PythonVariables): name and a
    /// double, long, bool or string. Only declared names: the worker sets exactly these, nothing else of the module.
    /// </param>
    public PythonCallResult Run(string code, IReadOnlyList<(PythonPort Port, object? Value)> inputs,
        IReadOnlyList<PythonPort> outputs, bool rgb, CancellationToken cancellationToken, TimeSpan? timeout = null,
        IReadOnlyList<(string Name, object Value)>? variables = null)
    {
        if (!IsAlive)
        {
            throw new InvalidOperationException("The Python worker is not running.");
        }
        var arrays = new List<Mat>();
        var inputSpecs = new JsonArray();
        foreach ((PythonPort port, object? value) in inputs)
        {
            switch (value)
            {
                case null:
                    inputSpecs.Add(new JsonObject { ["name"] = port.Name, ["type"] = port.Type.ToString(), ["kind"] = "none" });
                    break;
                case double number:
                    inputSpecs.Add(new JsonObject { ["name"] = port.Name, ["type"] = port.Type.ToString(), ["kind"] = "number", ["value"] = NumberToJson(number) });
                    break;
                case Mat mat:
                    inputSpecs.Add(new JsonObject
                    {
                        ["name"] = port.Name, ["type"] = port.Type.ToString(), ["kind"] = "array",
                        ["dtype"] = mat.Depth() == MatType.CV_32S ? "<i4" : "|u1",
                        ["shape"] = mat.Channels() == 1 ? new JsonArray(mat.Rows, mat.Cols) : new JsonArray(mat.Rows, mat.Cols, mat.Channels())
                    });
                    arrays.Add(mat);
                    break;
                default:
                    throw new ArgumentException($"Input '{port.Name}': unsupported value {value.GetType().Name}.", nameof(inputs));
            }
        }
        // [name, type, value] - with the type spelled out: JSON writes 2.0 as 2, and the code's float must stay a float.
        var variableSpecs = new JsonArray();
        foreach ((string name, object value) in variables ?? [])
        {
            string type = value switch
            {
                double => "float",
                long => "int",
                bool => "bool",
                string => "str",
                _ => throw new ArgumentException($"Variable '{name}': unsupported value {value.GetType().Name}.", nameof(variables))
            };
            variableSpecs.Add(new JsonArray(name, type, value is double number ? NumberToJson(number) : JsonValue.Create(value)));
        }
        var request = new JsonObject
        {
            ["op"] = "run",
            ["code"] = code,
            ["rgb"] = rgb,
            ["inputs"] = inputSpecs,
            ["variables"] = variableSpecs,
            ["outputs"] = new JsonArray(outputs.Select(o => (JsonNode)new JsonObject { ["name"] = o.Name, ["type"] = o.Type.ToString() }).ToArray()),
            ["blobs"] = arrays.Count
        };

        // While the code runs: watch the size of the worker's folder (a disk filled within the time limit is as bad as
        // a call that never ends).
        using var watch = new Timer(_ => CheckWorkDirectory(), null, 500, 500);
        try
        {
            Write(() => Send(request, arrays));
            JsonObject response = ReadHeader(timeout ?? _options.Timeout, cancellationToken, out int blobCount);
            string printed = response["printed"]?.GetValue<string>() ?? "";
            if (response["ok"]?.GetValue<bool>() != true)
            {
                SkipBlobs(blobCount);
                throw new PythonCodeException(response["error"]?.GetValue<string>() ?? "The code failed.",
                    response["traceback"]?.GetValue<string>() ?? "", printed);
            }
            return new PythonCallResult(ReadOutputs(response, outputs, blobCount, cancellationToken), printed);
        }
        catch (Exception ex) when (ex is not PythonCodeException)
        {
            Kill();
            throw;
        }
        finally
        {
            watch.Dispose();
            EmptyWorkDirectory(); // nothing carries over from one call to the next
        }
    }

    /// <summary>Every half second during a call: the size of the worker's folder, and on macOS its memory.</summary>
    private void CheckWorkDirectory()
    {
        long size;
        try
        {
            // Not FileInfo.Length: Windows updates the size in the folder listing only when a file is closed, so a
            // file still being written looks empty. The size of an open stream is always current.
            size = new DirectoryInfo(WorkDirectory).EnumerateFiles("*", SearchOption.AllDirectories).Sum(CurrentSize);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return; // files appearing and disappearing while counting: next round
        }
        if (size > _options.MaxWorkDirectoryBytes)
        {
            _killReason = $"The Python code wrote more than {_options.MaxWorkDirectoryBytes / (1024 * 1024)} MB into its temporary folder; its worker was stopped.";
            Kill();
            return;
        }
        // macOS does not enforce setrlimit's memory limits (Windows has the Job Object, Linux RLIMIT_AS): there the app
        // watches the worker's memory itself - from outside, where the code cannot switch it off.
        if (OperatingSystem.IsMacOS() && _process.MemoryInUse is { } used && used > _options.MemoryBytes)
        {
            _killReason = $"The Python code used more than {_options.MemoryBytes / (1024 * 1024)} MB of memory; its worker was stopped.";
            Kill();
        }
    }

    private static long CurrentSize(FileInfo file)
    {
        try
        {
            using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return stream.Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return file.Length; // opened exclusively by the worker: the listed size is the best there is
        }
    }

    private void EmptyWorkDirectory()
    {
        try
        {
            var folder = new DirectoryInfo(WorkDirectory);
            foreach (FileSystemInfo entry in folder.EnumerateFileSystemInfos())
            {
                if (entry is DirectoryInfo directory)
                {
                    directory.Delete(recursive: true);
                }
                else
                {
                    entry.Delete();
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A file the code still holds open: it goes with the worker's folder when the worker is disposed.
        }
    }

    /// <summary>Writes to the worker; when it is gone, says so instead of "the pipe has been ended".</summary>
    private void Write(Action write)
    {
        try
        {
            write();
        }
        catch (IOException ex)
        {
            _broken = true;
            throw new InvalidOperationException(_killReason ?? $"The Python worker stopped unexpectedly.{StderrTail()}", ex);
        }
    }

    /// <summary>A number for the protocol: NaN and the infinities as text - JSON has none, Python's float() reads these.</summary>
    private static JsonNode NumberToJson(double value) => double.IsFinite(value)
        ? JsonValue.Create(value)
        : JsonValue.Create(double.IsNaN(value) ? "nan" : value > 0 ? "inf" : "-inf");

    /// <summary>The same back (the worker writes Python's repr); null for anything else.</summary>
    private static double? NumberFromJson(JsonNode? node)
    {
        if (node is not JsonValue value)
        {
            return null;
        }
        if (value.TryGetValue(out double number))
        {
            return number;
        }
        return value.TryGetValue(out string? text)
            ? text switch { "nan" => double.NaN, "inf" => double.PositiveInfinity, "-inf" => double.NegativeInfinity, _ => null }
            : null;
    }

    private void Send(JsonObject header, IReadOnlyList<Mat> arrays)
    {
        byte[] json = Encoding.UTF8.GetBytes(header.ToJsonString());
        Span<byte> length = stackalloc byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(length, (uint)json.Length);
        _input.Write(length[..4]);
        _input.Write(json);
        foreach (Mat mat in arrays)
        {
            Mat source = mat.IsContinuous() ? mat : mat.Clone();
            try
            {
                ReadOnlySpan<byte> bytes = source.AsSpan<byte>();
                BinaryPrimitives.WriteUInt64LittleEndian(length, (ulong)bytes.Length);
                _input.Write(length);
                _input.Write(bytes);
            }
            finally
            {
                if (!ReferenceEquals(source, mat))
                {
                    source.Dispose();
                }
            }
        }
        _input.Flush();
    }

    /// <summary>Reads one message header, with a time limit; the worker is killed when it does not come in time.</summary>
    private JsonObject ReadHeader(TimeSpan timeout, CancellationToken cancellationToken, out int blobCount)
    {
        byte[] length = ReadExact(4, timeout, cancellationToken);
        uint size = BinaryPrimitives.ReadUInt32LittleEndian(length);
        if (size == 0 || size > MaxHeaderBytes)
        {
            throw Broken($"an answer header of {size} bytes");
        }
        JsonObject header;
        try
        {
            header = JsonNode.Parse(ReadExact((int)size, timeout, cancellationToken)) as JsonObject ?? throw Broken("an answer that is not a JSON object");
        }
        catch (JsonException)
        {
            throw Broken("an answer that is not valid JSON");
        }
        blobCount = header["blobs"]?.GetValue<int>() ?? 0;
        if (blobCount < 0 || blobCount > 256)
        {
            throw Broken($"{blobCount} arrays in one answer");
        }
        return header;
    }

    private List<object?> ReadOutputs(JsonObject response, IReadOnlyList<PythonPort> outputs, int blobCount,
        CancellationToken cancellationToken)
    {
        JsonArray specs = response["outputs"] as JsonArray ?? throw Broken("an answer without outputs");
        if (specs.Count != outputs.Count || specs.Count(s => s?["kind"]?.GetValue<string>() == "array") != blobCount)
        {
            throw Broken("outputs that do not match the request");
        }
        var values = new List<object?>(outputs.Count);
        long total = 0;
        try
        {
            for (int i = 0; i < specs.Count; i++)
            {
                JsonNode spec = specs[i]!;
                switch (spec["kind"]?.GetValue<string>())
                {
                    case "none":
                        values.Add(null);
                        break;
                    case "number" when outputs[i].Type == PythonPortType.Number:
                        values.Add(NumberFromJson(spec["value"]) ?? throw Broken($"a value that is no number for output '{outputs[i].Name}'"));
                        break;
                    case "array" when outputs[i].Type != PythonPortType.Number:
                        values.Add(ReadArray(spec, outputs[i], ref total, cancellationToken));
                        break;
                    default:
                        throw Broken($"a value of the wrong kind for output '{outputs[i].Name}'");
                }
            }
            return values;
        }
        catch
        {
            foreach (Mat mat in values.OfType<Mat>())
            {
                mat.Dispose();
            }
            throw;
        }
    }

    /// <summary>One array, checked BEFORE memory is allocated for it: type, dimensions, total size.</summary>
    private Mat ReadArray(JsonNode spec, PythonPort port, ref long total, CancellationToken cancellationToken)
    {
        string dtype = spec["dtype"]?.GetValue<string>() ?? "";
        int[] shape = (spec["shape"] as JsonArray)?.Select(d => d!.GetValue<int>()).ToArray() ?? [];
        bool labels = port.Type == PythonPortType.Labels;
        if ((labels ? "<i4" : "|u1") != dtype || shape.Length is < 2 or > 3 || shape.Any(d => d is <= 0 or > 100_000)
            || (shape.Length == 3 && (shape[2] is not (3 or 4) || port.Type != PythonPortType.Image)))
        {
            throw Broken($"an array {dtype} {string.Join("x", shape)} for output '{port.Name}'");
        }
        int channels = shape.Length == 3 ? shape[2] : 1;
        long bytes = (long)shape[0] * shape[1] * channels * (labels ? 4 : 1);
        total += bytes;
        if (total > _options.MaxOutputBytes)
        {
            throw Broken($"outputs larger than {_options.MaxOutputBytes / (1024 * 1024)} MB");
        }
        ulong announced = BinaryPrimitives.ReadUInt64LittleEndian(ReadExact(8, _options.Timeout, cancellationToken));
        if (announced != (ulong)bytes)
        {
            throw Broken($"{announced} bytes for an array of {bytes}");
        }
        var mat = new Mat(shape[0], shape[1], labels ? MatType.CV_32SC1 : MatType.CV_8UC(channels));
        try
        {
            ReadInto(mat.AsSpan<byte>(), _options.Timeout, cancellationToken);
            return mat;
        }
        catch
        {
            mat.Dispose();
            throw;
        }
    }

    /// <summary>
    /// The arrays of an answer that carries none the app wants (a failed call): read and thrown away - through ONE
    /// small buffer, never an array of the announced size, and all of them together within the output limit. A worker
    /// that announces 256 arrays of 512 MB each must not make the app allocate them.
    /// </summary>
    private void SkipBlobs(int count)
    {
        byte[] scratch = new byte[64 * 1024];
        ulong total = 0;
        // One time limit for all of it (not per piece: a worker sending a byte now and then must not keep the app here).
        long deadline = Environment.TickCount64 + (long)_options.Timeout.TotalMilliseconds;
        TimeSpan Left() => TimeSpan.FromMilliseconds(Math.Max(1, deadline - Environment.TickCount64));
        for (int i = 0; i < count; i++)
        {
            ulong size = BinaryPrimitives.ReadUInt64LittleEndian(ReadExact(8, Left(), CancellationToken.None));
            total += Math.Min(size, (ulong)long.MaxValue); // below the limit so far: this cannot overflow
            if (total > (ulong)_options.MaxOutputBytes)
            {
                throw Broken($"arrays of more than {_options.MaxOutputBytes / (1024 * 1024)} MB");
            }
            for (ulong left = size; left > 0;)
            {
                int part = (int)Math.Min(left, (ulong)scratch.Length);
                ReadInto(scratch.AsSpan(0, part), Left(), CancellationToken.None);
                left -= (ulong)part;
            }
        }
    }

    private byte[] ReadExact(int count, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var buffer = new byte[count];
        ReadInto(buffer, timeout, cancellationToken);
        return buffer;
    }

    /// <summary>
    /// Fills the buffer from the worker's stdout, giving up after the timeout or on cancellation. A blocking read
    /// cannot be interrupted portably, so it runs as a task and the worker is killed on giving up - which ends the read.
    /// </summary>
    private void ReadInto(Span<byte> target, TimeSpan timeout, CancellationToken cancellationToken)
    {
        byte[] buffer = new byte[Math.Min(target.Length, 1 << 20)];
        int done = 0;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);
        while (done < target.Length)
        {
            int wanted = Math.Min(buffer.Length, target.Length - done);
            Task<int> read = _output.ReadAsync(buffer, 0, wanted, CancellationToken.None);
            try
            {
                read.Wait(limit.Token);
            }
            catch (OperationCanceledException)
            {
                Kill();
                cancellationToken.ThrowIfCancellationRequested();
                throw new TimeoutException($"The Python code did not finish within {timeout.TotalSeconds:0} s; its worker was stopped.");
            }
            int n = read.Result;
            if (n == 0)
            {
                _broken = true;
                throw new InvalidOperationException(_killReason ?? $"The Python worker stopped unexpectedly.{StderrTail()}");
            }
            buffer.AsSpan(0, n).CopyTo(target[done..]);
            done += n;
        }
    }

    private InvalidOperationException Broken(string what)
    {
        _broken = true;
        return new InvalidOperationException($"The Python worker sent {what}; it was stopped.");
    }

    private async Task KeepStderrAsync()
    {
        try
        {
            using var reader = new StreamReader(_process.Error, Encoding.UTF8);
            while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                lock (_stderr)
                {
                    _stderr.AppendLine(line);
                    if (_stderr.Length > 16_000)
                    {
                        _stderr.Remove(0, _stderr.Length - 8_000); // only the end matters
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // The worker ended.
        }
    }

    private string StderrTail()
    {
        lock (_stderr)
        {
            string text = _stderr.ToString().Trim();
            return text.Length == 0 ? "" : $" Python said:\n{(text.Length > 2000 ? text[^2000..] : text)}";
        }
    }

    private void Kill()
    {
        _broken = true;
        _process.Kill();
    }

    public void Dispose()
    {
        Kill();
        _job?.Dispose();
        _process.Dispose();
        TryDelete(WorkDirectory);
    }

    private static void TryDelete(string folder)
    {
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A file still in use: the OS cleans the temp folder eventually.
        }
    }
}
