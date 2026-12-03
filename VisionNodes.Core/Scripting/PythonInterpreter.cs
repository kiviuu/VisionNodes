using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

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
        ? $"numpy is not installed in this Python. To fix it, {InstallAdvice("numpy scikit-image")}."
        : null;

    /// <summary>
    /// The command that installs the packages of Python nodes into THIS interpreter - in PowerShell's syntax on Windows
    /// (a quoted program needs the call operator &amp; there), in the shell's elsewhere.
    /// </summary>
    /// <remarks>For a Python managed by the system (<see cref="ExternallyManaged"/>) pip refuses: then the venv command.</remarks>
    public string PipInstallCommand => ExternallyManaged ? VenvCommand : PipCommand("numpy scikit-image");

    /// <summary>
    /// A Python managed by the operating system (PEP 668: Debian / Ubuntu's, Homebrew's): pip refuses to install into it
    /// ("externally-managed-environment") - a venv is the way.
    /// </summary>
    public bool ExternallyManaged { get; init; }

    /// <summary>
    /// Creates a venv for VisionNodes from this interpreter and installs the packages into it - one command for the
    /// user's terminal (PowerShell on Windows, bash / zsh elsewhere).
    /// </summary>
    public string VenvCommand => OperatingSystem.IsWindows()
        ? $"& \"{Path}\" -m venv \"$env:USERPROFILE\\venvs\\visionnodes\"; & \"$env:USERPROFILE\\venvs\\visionnodes\\Scripts\\python.exe\" -m pip install numpy scikit-image"
        : $"\"{Path}\" -m venv ~/venvs/visionnodes && ~/venvs/visionnodes/bin/python -m pip install numpy scikit-image";

    /// <summary>The words before a command: pip into this interpreter, or - where pip may not - a venv instead.</summary>
    private string InstallAdvice(string pipArguments) => ExternallyManaged
        ? $"this Python is managed by the system and pip does not install into it (PEP 668) - create a venv for VisionNodes: {VenvCommand} " +
          "(then choose it in Tools > Python nodes)"
        : $"install into the interpreter itself: {PipCommand(pipArguments)}";

    /// <summary>
    /// Packages numpy or scikit-image need that this interpreter does not have (as Python nodes see it: in isolated
    /// mode) - scikit-image is then installed, but fails as soon as code uses it.
    /// </summary>
    public IReadOnlyList<string> MissingDependencies { get; init; } = [];

    /// <summary>
    /// Of <see cref="MissingDependencies"/>: those installed only for the user (pip install --user). Python nodes do not
    /// see them - Python runs isolated (-I), without the user's own packages.
    /// </summary>
    public IReadOnlyList<string> OnlyForTheUser { get; init; } = [];

    /// <summary>The folder of the user's own packages (site.getusersitepackages()), which Python nodes do not see.</summary>
    public string UserSitePackages { get; init; } = "";

    /// <summary>Why Python nodes will fail although numpy is there, or null - with the way to fix it.</summary>
    public string? Warning
    {
        get
        {
            if (Numpy is null || MissingDependencies.Count == 0)
            {
                return null;
            }
            string names = string.Join(", ", MissingDependencies);
            string why = OnlyForTheUser.Count == 0
                ? "they are not installed in it."
                : $"{string.Join(", ", OnlyForTheUser)} {(OnlyForTheUser.Count == 1 ? "is" : "are")} installed only for your user " +
                  $"({UserSitePackages}), and Python nodes do not see such packages: they run Python isolated.";
            string fix = ExternallyManaged
                ? $"To fix it, {InstallAdvice("")}."
                : $"Install {(MissingDependencies.Count == 1 ? "it" : "them")} into the interpreter itself: {RepairCommand} - or, better, " +
                  "use a venv with only numpy and scikit-image";
            return $"numpy / scikit-image need {names}, which Python nodes cannot import from this interpreter: {why} {fix} " +
                   "(see the help page of the Python node, \"When something does not work\").";
        }
    }

    /// <summary>Installs <see cref="MissingDependencies"/> into the interpreter itself (also when they exist for the user), or null.</summary>
    public string? RepairCommand => MissingDependencies.Count == 0
        ? null
        : ExternallyManaged ? VenvCommand
        : PipCommand($"--ignore-installed {string.Join(" ", MissingDependencies)}");

    /// <summary>"python -m pip install ..." for this interpreter (PowerShell's syntax on Windows: &amp; before a quoted program).</summary>
    public string PipCommand(string arguments) => (OperatingSystem.IsWindows() ? "& " : "") + $"\"{Path}\" -m pip install {arguments}";

    /// <summary>Import names whose pip package is called differently.</summary>
    private static readonly Dictionary<string, string> PackageOfModule = new(StringComparer.Ordinal)
    {
        ["skimage"] = "scikit-image", ["sklearn"] = "scikit-learn", ["PIL"] = "pillow", ["cv2"] = "opencv-python",
        ["yaml"] = "pyyaml", ["bs4"] = "beautifulsoup4"
    };

    /// <summary>
    /// For an error "ModuleNotFoundError: No module named 'x'" of a node's code: why, and the command that fixes it -
    /// a package installed only for the user is the usual surprise. Null for any other error.
    /// </summary>
    public string? ExplainMissingModule(string error)
    {
        Match match = Regex.Match(error, @"No module named '(?<module>[A-Za-z0-9_]+)");
        if (!match.Success)
        {
            return null;
        }
        string module = match.Groups["module"].Value;
        string package = PackageOfModule.GetValueOrDefault(module, module);
        bool forTheUser = UserSitePackages.Length > 0
                          && (Directory.Exists(System.IO.Path.Combine(UserSitePackages, module))
                              || File.Exists(System.IO.Path.Combine(UserSitePackages, module + ".py")));
        return forTheUser
            ? $"'{module}' is installed only for your user ({UserSitePackages}); Python nodes do not see such packages, they run " +
              $"Python isolated. To fix it, {InstallAdvice("--ignore-installed " + package)} - or use a venv " +
              "(help page of the Python node: \"When something does not work\")."
            : $"'{module}' is not installed in the interpreter of Python nodes ({Path}). To fix it, {InstallAdvice(package)} " +
              $"- then press Check again in Tools > Python nodes{(ExternallyManaged ? "" : $" (or type {package} there and press Install)")}.";
    }

    /// <summary>Runs the interpreter once to find out what it is (a few seconds: it imports numpy and scikit-image).</summary>
    /// <exception cref="InvalidOperationException">Not a working Python 3.8+ (the audit hooks need 3.8).</exception>
    public static PythonInterpreter Probe(string path)
    {
        if (!File.Exists(path))
        {
            throw new InvalidOperationException($"'{path}' does not exist.");
        }
        const string Script = """
            import json, os, re, site, sys, sysconfig
            import importlib.metadata as metadata
            def version(name):
                try:
                    return __import__(name).__version__
                except Exception:
                    return None
            def normal(name):
                return re.sub(r"[-_.]+", "-", name).lower()
            def missing(distribution):
                # The packages a distribution needs (not those of its "extras") that cannot be found here.
                try:
                    requires = metadata.requires(distribution) or []
                except metadata.PackageNotFoundError:
                    return []
                names = []
                for requirement in requires:
                    if ";" in requirement and "extra" in requirement.split(";", 1)[1]:
                        continue
                    name = re.match(r"[A-Za-z0-9_.-]+", requirement).group(0)
                    try:
                        metadata.version(name)
                    except metadata.PackageNotFoundError:
                        names.append(name)
                return names
            user_site = site.getusersitepackages()
            try:
                user = {normal(d.metadata["Name"]) for d in metadata.distributions(path=[user_site]) if d.metadata["Name"]}
            except Exception:
                user = set()
            lacking = sorted(set(missing("numpy") + missing("scikit-image")), key=normal)
            print(json.dumps({
                "version": sys.version.split()[0], "ok": sys.version_info >= (3, 8),
                "base": getattr(sys, "_base_executable", sys.executable),
                "venv": sys.prefix != sys.base_prefix,
                "prefix": sys.prefix, "base_prefix": sys.base_prefix,
                "sites": site.getsitepackages(),
                "numpy": version("numpy"), "skimage": version("skimage"),
                "managed": sys.prefix == sys.base_prefix and os.path.exists(os.path.join(sysconfig.get_path("stdlib"), "EXTERNALLY-MANAGED")),
                "missing": lacking, "missing_for_user": [n for n in lacking if normal(n) in user], "user_site": user_site}))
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
            BasePrefix = info.GetProperty("base_prefix").GetString() ?? "",
            MissingDependencies = info.GetProperty("missing").EnumerateArray().Select(e => e.GetString()!).ToList(),
            OnlyForTheUser = info.GetProperty("missing_for_user").EnumerateArray().Select(e => e.GetString()!).ToList(),
            UserSitePackages = info.GetProperty("user_site").GetString() ?? "",
            ExternallyManaged = info.GetProperty("managed").GetBoolean()
        };
    }
}
