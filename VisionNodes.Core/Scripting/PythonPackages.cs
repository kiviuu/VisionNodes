using System.ComponentModel;
using System.Diagnostics;
using System.Text.RegularExpressions;
using VisionNodes.Core.IO;

namespace VisionNodes.Core.Scripting;

/// <summary>
/// Installs packages into the interpreter of Python nodes with pip - what the user would otherwise type into a terminal
/// (the command shown in Tools > Python nodes), started by the app on the user's explicit request.
/// </summary>
/// <remarks>
/// <para>
/// NOT in the sandbox, and it cannot be: pip downloads from the internet (PyPI) and writes into the interpreter's
/// folders - and a package's installation may run that package's own code. Exactly as when the user runs the command
/// themselves; the app only saves the typing. So: only after the user confirmed the exact command, never by itself.
/// </para>
/// <para>
/// Safe by construction: pip is started directly with an argument list - no shell, so nothing in a package name can
/// become a second command - and only plain package names are accepted (letters, digits, . _ -; no options, no URLs,
/// no paths, no versions). A name that pip would read as an option (starting with "-") cannot pass.
/// </para>
/// </remarks>
public static partial class PythonPackages
{
    /// <summary>Lines of pip's output kept for the window: the end matters (the result, the error).</summary>
    public const int MaxOutputLines = 400;

    /// <summary>The package names in a text ("numpy scikit-image", commas allowed).</summary>
    /// <exception cref="FormatException">A word is not a plain package name - with the word.</exception>
    public static IReadOnlyList<string> Parse(string? text)
    {
        var names = new List<string>();
        foreach (string word in (text ?? "").Split([' ', ',', ';', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (!PackageName().IsMatch(word))
            {
                throw new FormatException($"'{word}' is not a package name: letters, digits, '.', '_' and '-' only " +
                                          "(no options, versions, paths or addresses).");
            }
            if (!names.Contains(word, StringComparer.OrdinalIgnoreCase))
            {
                names.Add(word);
            }
        }
        return names;
    }

    /// <summary>The arguments of pip (after the interpreter): "-m pip install [--upgrade] [--ignore-installed] names...".</summary>
    /// <param name="ignoreInstalled">
    /// Install also what exists only for the user (pip install --user): Python nodes do not see those (PythonInterpreter.OnlyForTheUser).
    /// </param>
    /// <param name="upgrade">
    /// Also replace installed packages by their newest version - the fix for a package built for another NumPy.
    /// Without it pip leaves an installed package as it is ("Requirement already satisfied").
    /// </param>
    public static IReadOnlyList<string> Arguments(IReadOnlyList<string> packages, bool ignoreInstalled, bool upgrade = false)
    {
        if (packages.Count == 0 || packages.Any(p => !PackageName().IsMatch(p)))
        {
            throw new ArgumentException("Plain package names only.", nameof(packages));
        }
        return ["-m", "pip", "install", "--disable-pip-version-check", .. upgrade ? ["--upgrade"] : Array.Empty<string>(),
            .. ignoreInstalled ? ["--ignore-installed"] : Array.Empty<string>(), .. packages];
    }

    /// <summary>The command a user would type for the same (shown before pip runs): "python -m pip install [--upgrade] ...".</summary>
    public static string Command(PythonInterpreter python, IReadOnlyList<string> packages, bool ignoreInstalled, bool upgrade) =>
        python.PipCommand($"{(upgrade ? "--upgrade " : "")}{(ignoreInstalled ? "--ignore-installed " : "")}{string.Join(" ", packages)}");

    /// <summary>
    /// Runs pip and returns its exit code (0: installed). Every line it prints goes to <paramref name="output"/>.
    /// Cancelling stops pip (and what it started).
    /// </summary>
    public static Task<int> InstallAsync(PythonInterpreter python, IReadOnlyList<string> packages, bool ignoreInstalled,
        IProgress<string> output, CancellationToken cancellationToken, bool upgrade = false) =>
        RunPipAsync(python, Arguments(packages, ignoreInstalled, upgrade), output, cancellationToken);

    /// <summary>The packages of PyTorch: replaced together, so that torchvision fits torch.</summary>
    public static readonly IReadOnlyList<string> PyTorchPackages = ["torch", "torchvision"];

    /// <summary>
    /// The two pip steps that replace PyTorch by its build for NVIDIA cards: uninstall (pip keeps an installed
    /// "2.5.1+cpu" as it is, as the version number is the same), then install from PyTorch's own index.
    /// </summary>
    /// <param name="cudaBuild">One of <see cref="Training.GraphicsCard.CudaBuilds"/> ("cu126") - nothing else is accepted,
    /// so the download address is always PyTorch's.</param>
    public static IReadOnlyList<IReadOnlyList<string>> PyTorchCudaArguments(string cudaBuild)
    {
        if (!Training.GraphicsCard.CudaBuilds.Any(b => b.Build == cudaBuild))
        {
            throw new ArgumentException($"Unknown PyTorch build '{cudaBuild}'.", nameof(cudaBuild));
        }
        return
        [
            ["-m", "pip", "uninstall", "--disable-pip-version-check", "-y", .. PyTorchPackages],
            ["-m", "pip", "install", "--disable-pip-version-check", .. PyTorchPackages, "--index-url", Training.GraphicsCard.PyTorchIndex + cudaBuild]
        ];
    }

    /// <summary>The same two steps as commands to show before they run.</summary>
    public static IReadOnlyList<string> PyTorchCudaCommands(PythonInterpreter python, string cudaBuild)
    {
        IReadOnlyList<IReadOnlyList<string>> steps = PyTorchCudaArguments(cudaBuild);
        string prefix = (OperatingSystem.IsWindows() ? "& " : "") + $"\"{python.Path}\" ";
        return steps.Select(step => prefix + string.Join(" ", step.Where(a => a != "--disable-pip-version-check"))).ToList();
    }

    /// <summary>
    /// Replaces PyTorch by its CUDA build (see <see cref="PyTorchCudaArguments"/>). Returns pip's exit code: of the
    /// install if the uninstall worked, else of the uninstall (then the old PyTorch is still there).
    /// </summary>
    public static async Task<int> InstallPyTorchForCudaAsync(PythonInterpreter python, string cudaBuild, IProgress<string> output,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<IReadOnlyList<string>> steps = PyTorchCudaArguments(cudaBuild);
        int exit = await RunPipAsync(python, steps[0], output, cancellationToken);
        return exit != 0 ? exit : await RunPipAsync(python, steps[1], output, cancellationToken);
    }

    /// <summary>How pip is started: with "-m" Python imports from the working folder, so that is a neutral one.</summary>
    public static ProcessStartInfo PipStart(PythonInterpreter python, IReadOnlyList<string> arguments)
    {
        var start = new ProcessStartInfo(python.Executable)
        {
            WorkingDirectory = Programs.NeutralFolder,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true, // pip must never wait for an answer: its input is closed at once
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }
        start.Environment["PYTHONIOENCODING"] = "utf-8"; // package names and paths with any characters
        start.Environment["PIP_NO_INPUT"] = "1";
        return start;
    }

    private static async Task<int> RunPipAsync(PythonInterpreter python, IReadOnlyList<string> arguments, IProgress<string> output,
        CancellationToken cancellationToken)
    {
        using var process = new Process { StartInfo = PipStart(python, arguments), EnableRaisingEvents = true };
        process.OutputDataReceived += (_, e) => Report(e.Data);
        process.ErrorDataReceived += (_, e) => Report(e.Data);
        try
        {
            process.Start();
        }
        catch (Win32Exception ex)
        {
            throw new InvalidOperationException($"'{python.Executable}' could not be started: {ex.Message}", ex);
        }
        process.StandardInput.Close();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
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
        return process.ExitCode;

        void Report(string? line)
        {
            if (line is not null)
            {
                output.Report(line);
            }
        }
    }

    // PEP 508's names: a letter or digit first and last, . _ - inside. Nothing pip could read as an option.
    [GeneratedRegex(@"^[A-Za-z0-9](?:[A-Za-z0-9._-]{0,98}[A-Za-z0-9])?$")]
    private static partial Regex PackageName();
}
