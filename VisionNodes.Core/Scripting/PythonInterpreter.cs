using System.Diagnostics;
using System.Text.Json;

namespace VisionNodes.Core.Scripting;

/// <summary>
/// A Python interpreter the user chose, examined once: which executable really runs, its version, and whether numpy
/// and scikit-image are installed.
/// </summary>
/// <remarks>
/// On Windows a venv's python.exe is a small launcher that starts the base interpreter as a SECOND process. A worker
/// must be exactly one process (its Job Object allows no children), so the base interpreter is started directly and
/// the venv's site-packages are added by the worker itself - the same packages, one process.
/// </remarks>
public sealed record PythonInterpreter(string Path, string Executable, IReadOnlyList<string> ExtraSitePackages,
    string Version, string? Numpy, string? ScikitImage)
{
    /// <summary>sys.prefix: the venv (or the installation itself when there is no venv).</summary>
    public string Prefix { get; init; } = "";

    /// <summary>sys.base_prefix: the Python installation.</summary>
    public string BasePrefix { get; init; } = "";

    /// <summary>What to tell the user when something is missing (null = ready for Python nodes).</summary>
    public string? Problem => Numpy is null
        ? $"numpy is not installed in this Python. Install it with: {PipInstallCommand}"
        : null;

    /// <summary>
    /// The command that installs the packages of Python nodes into THIS interpreter - in PowerShell's syntax on Windows
    /// (a quoted program needs the call operator &amp; there), in the shell's elsewhere.
    /// </summary>
    public string PipInstallCommand => (OperatingSystem.IsWindows() ? "& " : "") + $"\"{Path}\" -m pip install numpy scikit-image";

    /// <summary>Runs the interpreter once to find out what it is (a few seconds: it imports numpy and scikit-image).</summary>
    /// <exception cref="InvalidOperationException">Not a working Python 3.8+ (the audit hooks need 3.8).</exception>
    public static PythonInterpreter Probe(string path)
    {
        if (!File.Exists(path))
        {
            throw new InvalidOperationException($"'{path}' does not exist.");
        }
        const string Script = """
            import json, site, sys
            def version(name):
                try:
                    return __import__(name).__version__
                except Exception:
                    return None
            print(json.dumps({
                "version": sys.version.split()[0], "ok": sys.version_info >= (3, 8),
                "base": getattr(sys, "_base_executable", sys.executable),
                "venv": sys.prefix != sys.base_prefix,
                "prefix": sys.prefix, "base_prefix": sys.base_prefix,
                "sites": site.getsitepackages(),
                "numpy": version("numpy"), "skimage": version("skimage")}))
            """;
        var start = new ProcessStartInfo(path)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (string argument in new[] { "-I", "-B", "-c", Script })
        {
            start.ArgumentList.Add(argument);
        }
        using Process process = Process.Start(start) ?? throw new InvalidOperationException($"'{path}' could not be started.");
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        Task<string> errors = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(60_000))
        {
            process.Kill(entireProcessTree: true);
            throw new InvalidOperationException($"'{path}' did not answer within a minute.");
        }
        JsonElement info;
        try
        {
            info = JsonDocument.Parse(output.Result.Trim()).RootElement;
        }
        catch (JsonException)
        {
            throw new InvalidOperationException($"'{path}' is not a working Python: {errors.Result.Trim()}");
        }
        if (!info.GetProperty("ok").GetBoolean())
        {
            throw new InvalidOperationException($"Python {info.GetProperty("version").GetString()} is too old: Python nodes need 3.8 or newer.");
        }

        string executable = path;
        var extraSites = new List<string>();
        if (OperatingSystem.IsWindows() && info.GetProperty("venv").GetBoolean())
        {
            executable = info.GetProperty("base").GetString() ?? path;
            extraSites.AddRange(info.GetProperty("sites").EnumerateArray().Select(e => e.GetString()!)
                .Where(s => s.Contains("site-packages", StringComparison.OrdinalIgnoreCase)));
        }
        return new PythonInterpreter(path, executable, extraSites, info.GetProperty("version").GetString()!,
            info.GetProperty("numpy").GetString(), info.GetProperty("skimage").GetString())
        {
            Prefix = info.GetProperty("prefix").GetString() ?? "",
            BasePrefix = info.GetProperty("base_prefix").GetString() ?? ""
        };
    }
}
