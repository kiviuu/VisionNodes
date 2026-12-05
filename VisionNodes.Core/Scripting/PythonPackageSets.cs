using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace VisionNodes.Core.Scripting;

/// <summary>A named group of pip packages for one purpose ("Model training": ultralytics).</summary>
/// <param name="Packages">Plain pip names (<see cref="PythonPackages.Parse"/> accepts them).</param>
public sealed record PythonPackageSet(string Name, string Description, IReadOnlyList<string> Packages);

/// <summary>
/// The packages the app's Python features use, as sets the user can install with one click in Tools > Python nodes -
/// and a quick look at which of them an interpreter already has.
/// </summary>
/// <remarks>
/// Deliberately short: every package installed into the interpreter of Python nodes can be used by their code (see
/// the security notice), so only what a feature of the app needs or what node code commonly uses is offered. No
/// OpenCV: Ultralytics brings opencv-python, and a second OpenCV package (opencv-contrib-python) in the same
/// environment overwrites its files - a broken cv2.
/// </remarks>
public static class PythonPackageSets
{
    public static readonly PythonPackageSet PythonNodes = new("Python nodes",
        "What Python nodes need: arrays and scikit-image's algorithms.", ["numpy", "scikit-image"]);

    public static readonly PythonPackageSet Training = new("Model training",
        "Train YOLO models from a Dataset node (Ultralytics, with PyTorch: a few GB). On Windows pip installs PyTorch for " +
        "the processor only - for an NVIDIA graphics card see the help.", ["ultralytics"]);

    public static readonly PythonPackageSet Science = new("Extras for your own code",
        "Often used in Python nodes: SciPy, scikit-learn (machine learning), pandas (tables), matplotlib (plots).",
        ["scipy", "scikit-learn", "pandas", "matplotlib"]);

    public static IReadOnlyList<PythonPackageSet> All { get; } = [PythonNodes, Training, Science];

    /// <summary>
    /// The installed version of each package (pip name), null = not installed - as Python nodes see it (isolated mode:
    /// not the packages installed only for the user). Reads the packages' metadata only: no package's code runs.
    /// </summary>
    public static async Task<IReadOnlyDictionary<string, string?>> VersionsAsync(PythonInterpreter python,
        IReadOnlyList<string> packages, CancellationToken cancellationToken)
    {
        if (packages.Count == 0)
        {
            return new Dictionary<string, string?>();
        }
        var start = new ProcessStartInfo(python.Executable)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8
        };
        // The names are arguments of the script (sys.argv), never part of its code: nothing in them can run.
        foreach (string argument in (string[])["-I", "-c", VersionsScript, .. PythonPackages.Parse(string.Join(" ", packages))])
        {
            start.ArgumentList.Add(argument);
        }
        start.Environment["PYTHONIOENCODING"] = "utf-8";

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
        Task<string> error = process.StandardError.ReadToEndAsync(cancellationToken);
        string output = await process.StandardOutput.ReadToEndAsync(cancellationToken);
        await error;
        await process.WaitForExitAsync(cancellationToken);

        string? json = output.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.StartsWith("VERSIONS ", StringComparison.Ordinal));
        if (json is null)
        {
            throw new InvalidOperationException("Python did not report the installed packages.");
        }
        var versions = JsonSerializer.Deserialize<Dictionary<string, string?>>(json["VERSIONS ".Length..])
                       ?? throw new InvalidOperationException("Python did not report the installed packages.");
        return versions;
    }

    private const string VersionsScript = """
        import json, sys
        from importlib import metadata
        result = {}
        for name in sys.argv[1:]:
            try:
                result[name] = metadata.version(name)
            except metadata.PackageNotFoundError:
                result[name] = None
        sys.stdout.write("VERSIONS " + json.dumps(result) + "\n")
        """;
}
