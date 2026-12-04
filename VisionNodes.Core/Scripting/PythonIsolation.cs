namespace VisionNodes.Core.Scripting;

/// <summary>How well Python nodes are isolated right now - from the strongest down.</summary>
public enum PythonIsolationLevel
{
    /// <summary>Python nodes cannot run yet (no notice confirmed, no interpreter, numpy missing...).</summary>
    NotReady,

    /// <summary>No system sandbox: only the worker process, its limits and the Python guard protect.</summary>
    None,

    /// <summary>A sandbox that closes part of the way out: Windows Low Integrity (no writes, but reads and network).</summary>
    Partial,

    /// <summary>A sandbox without network and without the user's files: AppContainer, bubblewrap, sandbox-exec.</summary>
    Full
}

/// <summary>
/// The isolation of Python nodes as the user should see it - on every Python node and in Tools > Python nodes, with
/// ONE wording for both: a short label, and a description that says what is and is not protected.
/// </summary>
public sealed record PythonIsolation(PythonIsolationLevel Level, string Label, string Description)
{
    /// <summary>What a system sandbox does, in one sentence.</summary>
    public static string Describe(PythonSandboxKind kind) => kind switch
    {
        PythonSandboxKind.AppContainer => "AppContainer: no network, no access to your files.",
        PythonSandboxKind.LowIntegrity => "Low Integrity Level: Windows refuses writes to your files and registry.",
        PythonSandboxKind.Bubblewrap => "bubblewrap: no network, your home folder hidden, the system read-only.",
        PythonSandboxKind.MacSandbox => "sandbox-exec: no network, no new programs, writes only into the temporary folder.",
        _ => "None: only the worker process, its limits and the Python guard protect."
    };

    /// <summary>
    /// The current state. Reads the sandbox's folder permissions on Windows (Sandbox): call it when the runtime
    /// changes, not for every drawn frame.
    /// </summary>
    public static PythonIsolation Of(PythonRuntime? runtime)
    {
        if (runtime is null)
        {
            return new(PythonIsolationLevel.NotReady, "no Python", "Python nodes cannot run here (no Python set up).");
        }
        if (runtime.NotReadyReason is { } reason)
        {
            return new(PythonIsolationLevel.NotReady, "not set up", reason);
        }
        if (runtime.Sandbox is not { } sandbox)
        {
            return new(PythonIsolationLevel.NotReady, "not set up", "The Python interpreter has not been checked yet.");
        }
        PythonIsolationLevel level = sandbox.Kind switch
        {
            PythonSandboxKind.AppContainer or PythonSandboxKind.Bubblewrap or PythonSandboxKind.MacSandbox => PythonIsolationLevel.Full,
            PythonSandboxKind.LowIntegrity => PythonIsolationLevel.Partial,
            _ => PythonIsolationLevel.None
        };
        string label = sandbox.Kind switch
        {
            PythonSandboxKind.AppContainer => "AppContainer",
            PythonSandboxKind.LowIntegrity => "Low Integrity",
            PythonSandboxKind.Bubblewrap => "bubblewrap",
            PythonSandboxKind.MacSandbox => "sandbox-exec",
            _ => "no sandbox"
        };
        string description = $"System sandbox - {Describe(sandbox.Kind)}";
        return new(level, label, sandbox.Warning is { } warning ? $"{description}\n{warning}" : description);
    }
}
