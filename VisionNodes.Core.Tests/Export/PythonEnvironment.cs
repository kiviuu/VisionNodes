using System.Diagnostics;

namespace VisionNodes.Core.Tests.Export;

/// <summary>
/// The Python the golden tests run the exported scripts with. Set the environment variable VISIONNODES_PYTHON to a
/// python executable that has numpy and opencv-contrib-python (best: the versions in PythonExportVersions):
/// <code>
/// python -m venv .venv
/// .venv\Scripts\python -m pip install numpy opencv-contrib-python==4.14.0.94
/// set VISIONNODES_PYTHON=.venv\Scripts\python.exe
/// </code>
/// Without it the Python tests are skipped (the rest of the suite does not need Python).
/// </summary>
internal static class PythonEnvironment
{
    private static readonly Lazy<(string? Executable, string? Problem)> Found =
        new(() => Find("import cv2, numpy; print(cv2.__version__)", "cv2 / numpy"));

    /// <summary>The Python node's tests need numpy only (scikit-image where it is there): a lighter setup, e.g. in CI.</summary>
    private static readonly Lazy<(string? Executable, string? Problem)> FoundForNodes =
        new(() => Find("import numpy; print(numpy.__version__)", "numpy"));

    /// <summary>The built-in examples of the Python node use scikit-image (and SciPy, which it needs).</summary>
    private static readonly Lazy<(string? Executable, string? Problem)> FoundForExamples =
        new(() => Find("import numpy, scipy, skimage; print(skimage.__version__)", "numpy / scipy / scikit-image"));

    public static string? NodeExecutable => FoundForNodes.Value.Executable;

    public static string? NodeSkipReason => FoundForNodes.Value.Problem;

    public static string? ScikitImageSkipReason => FoundForExamples.Value.Problem;

    public static string? Executable => Found.Value.Executable;

    /// <summary>Why the Python tests are skipped; null when Python is ready.</summary>
    public static string? SkipReason => Found.Value.Problem;

    private static (string?, string?) Find(string check, string modules)
    {
        string? python = Environment.GetEnvironmentVariable("VISIONNODES_PYTHON");
        if (string.IsNullOrWhiteSpace(python))
        {
            return (null, "Set VISIONNODES_PYTHON to a python with numpy and opencv-contrib-python to run the Python export tests.");
        }
        try
        {
            (int exit, string output) = Run(python, ["-c", check], TimeSpan.FromSeconds(60));
            return exit == 0 ? (python, null) : (null, $"VISIONNODES_PYTHON cannot import {modules}: {output}");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return (null, $"VISIONNODES_PYTHON ('{python}') cannot be started: {ex.Message}");
        }
    }

    /// <summary>Runs Python and returns its exit code and everything it printed.</summary>
    public static (int ExitCode, string Output) Run(string python, IEnumerable<string> arguments, TimeSpan timeout)
    {
        var start = new ProcessStartInfo(python)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }
        using Process process = Process.Start(start) ?? throw new InvalidOperationException("Python did not start.");
        // Both streams read asynchronously: reading one to the end while the other fills its buffer would deadlock.
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        Task<string> errors = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(timeout))
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException($"Python did not finish within {timeout.TotalSeconds:0} s.");
        }
        return (process.ExitCode, output.Result + errors.Result);
    }
}

/// <summary>A [Theory] that is skipped (with the reason) when no Python is set up - see PythonEnvironment.</summary>
public sealed class PythonTheoryAttribute : TheoryAttribute
{
    public PythonTheoryAttribute()
    {
        if (PythonEnvironment.SkipReason is { } reason)
        {
            Skip = reason;
        }
    }
}

/// <summary>A [Theory] for the Python node's scikit-image examples: skipped without numpy, scipy and scikit-image.</summary>
public sealed class ScikitImageTheoryAttribute : TheoryAttribute
{
    public ScikitImageTheoryAttribute()
    {
        if (PythonEnvironment.ScikitImageSkipReason is { } reason)
        {
            Skip = reason;
        }
    }
}

/// <summary>A [Fact] for the Python node's scikit-image examples: skipped without numpy, scipy and scikit-image.</summary>
public sealed class ScikitImageFactAttribute : FactAttribute
{
    public ScikitImageFactAttribute()
    {
        if (PythonEnvironment.ScikitImageSkipReason is { } reason)
        {
            Skip = reason;
        }
    }
}

/// <summary>A [Fact] for the Python node: skipped when VISIONNODES_PYTHON has no numpy.</summary>
public sealed class PythonNodeFactAttribute : FactAttribute
{
    public PythonNodeFactAttribute()
    {
        if (PythonEnvironment.NodeSkipReason is { } reason)
        {
            Skip = reason;
        }
    }
}

/// <summary>The same for a [Theory].</summary>
public sealed class PythonNodeTheoryAttribute : TheoryAttribute
{
    public PythonNodeTheoryAttribute()
    {
        if (PythonEnvironment.NodeSkipReason is { } reason)
        {
            Skip = reason;
        }
    }
}

/// <summary>A [Fact] that is skipped (with the reason) when no Python is set up - see PythonEnvironment.</summary>
public sealed class PythonFactAttribute : FactAttribute
{
    public PythonFactAttribute()
    {
        if (PythonEnvironment.SkipReason is { } reason)
        {
            Skip = reason;
        }
    }
}
