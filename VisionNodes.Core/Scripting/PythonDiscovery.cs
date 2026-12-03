using System.Text.RegularExpressions;

namespace VisionNodes.Core.Scripting;

/// <summary>Where a found interpreter comes from - the list shows it, so a venv is told apart from the system's Python.</summary>
public enum PythonOrigin
{
    /// <summary>A virtual environment (python -m venv, virtualenv, Poetry, Pipenv) - the recommended choice.</summary>
    VirtualEnvironment,

    /// <summary>A conda environment (Anaconda, Miniconda, Miniforge), the base one included.</summary>
    Conda,

    /// <summary>A Python installation (python.org, the system's, Homebrew, pyenv).</summary>
    Installation
}

/// <summary>
/// An interpreter found on the disk, described WITHOUT running it: the version and the packages are read from its
/// files (pyvenv.cfg, the names of the packages' .dist-info folders).
/// </summary>
/// <param name="Path">The python executable.</param>
/// <param name="Environment">The environment's folder (sys.prefix): two paths into the same environment are one entry.</param>
/// <param name="Version">"3.13" or "3.13.1" - as precise as the files say; null when unknown.</param>
public sealed record PythonCandidate(string Path, string Environment, PythonOrigin Origin, string? Version, string? Numpy,
    string? ScikitImage)
{
    /// <summary>numpy is there: Python nodes can run (scikit-image is needed only by code that imports it).</summary>
    public bool HasNumpy => Numpy is not null;

    /// <summary>"venv · Python 3.13.1 · numpy 2.3.4 · scikit-image 0.25.2" - for the list.</summary>
    public string Description
    {
        get
        {
            string origin = Origin switch
            {
                PythonOrigin.VirtualEnvironment => "venv",
                PythonOrigin.Conda => "conda",
                _ => "installation"
            };
            return $"{origin} · Python {Version ?? "?"} · numpy {Numpy ?? "missing"} · scikit-image {ScikitImage ?? "missing"}";
        }
    }
}

/// <summary>
/// Finds the Python interpreters on this computer, like an IDE's interpreter list: the usual installation folders,
/// conda and pyenv, virtual environments in the usual places and next to the user's projects, and PATH.
/// </summary>
/// <remarks>
/// <para>
/// NOTHING IS RUN. An interpreter is described from its files only - starting it would run code of every environment
/// found (its startup files, the packages' .pth files) without the user having chosen it. Only the interpreter the
/// user then picks is started (PythonInterpreter.Probe), and that check gives the exact versions.
/// </para>
/// <para>
/// Not found: environments in unusual folders, Windows Store Python (its python.exe in WindowsApps is a
/// redirect into the Store, not an interpreter a worker can be started from). The user can still browse for any.
/// </para>
/// </remarks>
public static partial class PythonDiscovery
{
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>
    /// The interpreters found, the most useful first: with numpy and scikit-image, then with numpy, then the rest; venvs
    /// before conda before installations; newer versions first.
    /// </summary>
    /// <param name="projectFolders">Folders of the user's projects: a .venv / venv / env inside them is found too.</param>
    /// <param name="standardLocations">False only in tests: search just <paramref name="projectFolders"/>.</param>
    public static IReadOnlyList<PythonCandidate> Find(IEnumerable<string>? projectFolders = null, bool standardLocations = true)
    {
        var executables = new List<string>();
        foreach (string folder in projectFolders ?? [])
        {
            foreach (string name in new[] { ".venv", "venv", "env", "" })
            {
                executables.AddRange(ExecutablesIn(name.Length == 0 ? folder : System.IO.Path.Combine(folder, name)));
            }
        }
        if (standardLocations)
        {
            executables.AddRange(StandardExecutables());
        }

        var found = new Dictionary<string, PythonCandidate>(PathComparer); // by environment: one entry each
        foreach (string executable in executables)
        {
            PythonCandidate? candidate = Inspect(executable);
            if (candidate is not null)
            {
                found.TryAdd(candidate.Environment, candidate);
            }
        }
        return found.Values
            .OrderByDescending(c => c.HasNumpy && c.ScikitImage is not null)
            .ThenByDescending(c => c.HasNumpy)
            .ThenBy(c => c.Origin)
            .ThenByDescending(c => ParseVersion(c.Version))
            .ThenBy(c => c.Path, PathComparer)
            .ToList();
    }

    /// <summary>Describes one python executable from its files, or null when it is not one (or cannot be read).</summary>
    public static PythonCandidate? Inspect(string executable)
    {
        try
        {
            var file = new FileInfo(executable);
            if (!file.Exists || IsStoreRedirect(file.FullName))
            {
                return null;
            }
            string bin = file.DirectoryName!;
            // The environment's root: <root>\python.exe and <root>\Scripts\python.exe (Windows), <root>/bin/python (others).
            string? parent = Directory.GetParent(bin)?.FullName;
            string root = OperatingSystem.IsWindows()
                ? string.Equals(System.IO.Path.GetFileName(bin), "Scripts", StringComparison.OrdinalIgnoreCase) && parent is not null ? parent : bin
                : string.Equals(System.IO.Path.GetFileName(bin), "bin", StringComparison.Ordinal) && parent is not null ? parent : bin;

            Dictionary<string, string> config = ReadPyvenvConfig(System.IO.Path.Combine(root, "pyvenv.cfg"));
            bool venv = config.Count > 0;
            var sites = new List<string>(SitePackages(root));
            if (venv && config.TryGetValue("include-system-site-packages", out string? shared)
                     && shared.Equals("true", StringComparison.OrdinalIgnoreCase)
                     && config.TryGetValue("home", out string? home))
            {
                // The base installation's packages count too ("home" is the folder of the base python).
                string baseHome = home.TrimEnd('/', '\\');
                string baseRoot = OperatingSystem.IsWindows() || !baseHome.EndsWith("/bin", StringComparison.Ordinal)
                    ? baseHome
                    : Directory.GetParent(baseHome)?.FullName ?? baseHome;
                sites.AddRange(SitePackages(baseRoot));
            }
            string? version = config.GetValueOrDefault("version_info") ?? config.GetValueOrDefault("version") ?? VersionFromFiles(root);
            PythonOrigin origin = venv ? PythonOrigin.VirtualEnvironment
                : Directory.Exists(System.IO.Path.Combine(root, "conda-meta")) ? PythonOrigin.Conda
                : PythonOrigin.Installation;
            if (!venv && origin == PythonOrigin.Installation && version is null)
            {
                return null; // neither a venv nor a recognisable installation: some other "python" program
            }
            return new PythonCandidate(file.FullName, root, origin, Shorten(version), PackageVersion(sites, "numpy"),
                PackageVersion(sites, "scikit_image"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null; // a folder we may not read, a broken link: simply not listed
        }
    }

    // ---- where to look ----

    private static IEnumerable<string> StandardExecutables()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var roots = new List<string>(); // environment roots (or bin folders) to check
        // Virtual environments in the usual places: virtualenvwrapper, ~/venvs, Poetry, Pipenv.
        var venvParents = new List<string>
        {
            System.IO.Path.Combine(home, ".virtualenvs"), System.IO.Path.Combine(home, "Envs"),
            System.IO.Path.Combine(home, "venvs"), System.IO.Path.Combine(home, ".venvs"),
            System.IO.Path.Combine(home, ".local", "share", "virtualenvs"), System.IO.Path.Combine(home, ".cache", "pypoetry", "virtualenvs"),
            System.IO.Path.Combine(home, "Library", "Caches", "pypoetry", "virtualenvs")
        };
        roots.Add(System.IO.Path.Combine(home, ".venv"));
        // conda: the base environment and every env of it.
        foreach (string conda in new[] { "anaconda3", "miniconda3", "miniforge3", "mambaforge", "Anaconda3", "Miniconda3" })
        {
            string condaRoot = System.IO.Path.Combine(home, conda);
            roots.Add(condaRoot);
            venvParents.Add(System.IO.Path.Combine(condaRoot, "envs"));
            if (OperatingSystem.IsWindows())
            {
                string allUsers = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), conda);
                roots.Add(allUsers);
                venvParents.Add(System.IO.Path.Combine(allUsers, "envs"));
            }
            else
            {
                roots.Add(System.IO.Path.Combine("/opt", conda));
                venvParents.Add(System.IO.Path.Combine("/opt", conda, "envs"));
            }
        }
        venvParents.Add(System.IO.Path.Combine(home, ".conda", "envs"));
        // pyenv (pyenv-win on Windows).
        venvParents.Add(System.IO.Path.Combine(home, ".pyenv", "versions"));
        venvParents.Add(System.IO.Path.Combine(home, ".pyenv", "pyenv-win", "versions"));

        if (OperatingSystem.IsWindows())
        {
            // python.org installers: per user and for all users; old installers put it straight on C:\.
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            venvParents.Add(System.IO.Path.Combine(local, "Programs", "Python"));
            venvParents.Add(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
            venvParents.Add(System.IO.Path.Combine(local, "pypoetry", "Cache", "virtualenvs"));
            roots.AddRange(Directory.Exists(@"C:\") ? Directory.EnumerateDirectories(@"C:\", "Python3*") : []);
            roots.AddRange(RegisteredInstallations());
        }
        else
        {
            roots.AddRange(["/usr", "/usr/local", "/opt/homebrew", "/opt/local"]);
            // python.org installers on macOS.
            venvParents.Add("/Library/Frameworks/Python.framework/Versions");
            venvParents.Add(System.IO.Path.Combine(home, "Library", "Frameworks", "Python.framework", "Versions"));
        }

        foreach (string parent in venvParents.Where(Directory.Exists))
        {
            foreach (string child in SafeDirectories(parent))
            {
                // Program Files has many folders: only the Python ones.
                if (!string.Equals(parent, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), StringComparison.OrdinalIgnoreCase)
                    || System.IO.Path.GetFileName(child).StartsWith("Python", StringComparison.OrdinalIgnoreCase))
                {
                    roots.Add(child);
                }
            }
        }
        foreach (string root in roots.Where(Directory.Exists))
        {
            foreach (string executable in ExecutablesIn(root))
            {
                yield return executable;
            }
        }
        // PATH last: the same interpreters as above usually, but also ones installed elsewhere.
        foreach (string folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(System.IO.Path.PathSeparator,
                     StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            foreach (string name in ExecutableNames())
            {
                string candidate = System.IO.Path.Combine(folder, name);
                if (File.Exists(candidate))
                {
                    yield return candidate;
                }
            }
        }
    }

    /// <summary>The python executables of an environment root (or of a bin / Scripts folder).</summary>
    private static IEnumerable<string> ExecutablesIn(string root)
    {
        if (!Directory.Exists(root))
        {
            yield break;
        }
        string[] folders = OperatingSystem.IsWindows() ? [root, System.IO.Path.Combine(root, "Scripts")] : [System.IO.Path.Combine(root, "bin"), root];
        foreach (string folder in folders)
        {
            foreach (string name in ExecutableNames())
            {
                string candidate = System.IO.Path.Combine(folder, name);
                if (File.Exists(candidate))
                {
                    yield return candidate;
                }
            }
        }
    }

    private static string[] ExecutableNames() => OperatingSystem.IsWindows() ? ["python.exe"] : ["python3", "python"];

    /// <summary>Windows: installations registered by their installers (PEP 514) - also those in unusual folders.</summary>
    private static IEnumerable<string> RegisteredInstallations()
    {
        if (!OperatingSystem.IsWindows())
        {
            return [];
        }
        var folders = new List<string>();
        foreach (Microsoft.Win32.RegistryKey hive in new[] { Microsoft.Win32.Registry.CurrentUser, Microsoft.Win32.Registry.LocalMachine })
        {
            try
            {
                using Microsoft.Win32.RegistryKey? python = hive.OpenSubKey(@"Software\Python");
                foreach (string company in python?.GetSubKeyNames() ?? [])
                {
                    using Microsoft.Win32.RegistryKey? companyKey = python!.OpenSubKey(company);
                    foreach (string tag in companyKey?.GetSubKeyNames() ?? [])
                    {
                        using Microsoft.Win32.RegistryKey? install = companyKey!.OpenSubKey($@"{tag}\InstallPath");
                        if (install?.GetValue(null) is string folder && folder.Length > 0)
                        {
                            folders.Add(folder);
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
            {
                // A key we may not read: the folders above still find most installations.
            }
        }
        return folders;
    }

    private static IEnumerable<string> SafeDirectories(string parent)
    {
        try
        {
            return Directory.EnumerateDirectories(parent).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>The Microsoft Store's "python.exe" (WindowsApps): a redirect, not an interpreter.</summary>
    private static bool IsStoreRedirect(string path) =>
        OperatingSystem.IsWindows() && path.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase);

    // ---- reading an environment's files ----

    private static Dictionary<string, string> ReadPyvenvConfig(string file)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(file))
        {
            return values;
        }
        foreach (string line in File.ReadLines(file))
        {
            int equals = line.IndexOf('=');
            if (equals > 0)
            {
                values[line[..equals].Trim()] = line[(equals + 1)..].Trim();
            }
        }
        return values;
    }

    /// <summary>The folders a worker (python -I) imports packages from: no user site-packages, as in the worker.</summary>
    private static IEnumerable<string> SitePackages(string root)
    {
        if (OperatingSystem.IsWindows())
        {
            return new[] { System.IO.Path.Combine(root, "Lib", "site-packages") }.Where(Directory.Exists);
        }
        string lib = System.IO.Path.Combine(root, "lib");
        if (!Directory.Exists(lib))
        {
            return [];
        }
        // lib/python3.13/site-packages; Debian / Ubuntu: lib/python3/dist-packages and lib/python3.12/dist-packages.
        return SafeDirectories(lib)
            .Where(d => System.IO.Path.GetFileName(d).StartsWith("python3", StringComparison.Ordinal))
            .SelectMany(d => new[] { System.IO.Path.Combine(d, "site-packages"), System.IO.Path.Combine(d, "dist-packages") })
            .Where(Directory.Exists);
    }

    /// <summary>The version of an installed package from its metadata folder (numpy-2.3.4.dist-info), or null.</summary>
    private static string? PackageVersion(IEnumerable<string> sites, string distribution)
    {
        foreach (string site in sites)
        {
            foreach (string folder in SafeDirectories(site))
            {
                Match match = MetadataFolder().Match(System.IO.Path.GetFileName(folder));
                if (match.Success && string.Equals(match.Groups["name"].Value.Replace('-', '_'), distribution, StringComparison.OrdinalIgnoreCase))
                {
                    return match.Groups["version"].Value;
                }
            }
        }
        return null;
    }

    /// <summary>The version of an installation from its files: python313.dll (Windows), lib/python3.13 (others).</summary>
    private static string? VersionFromFiles(string root)
    {
        IEnumerable<string> names = OperatingSystem.IsWindows()
            ? SafeFiles(root, "python3*.dll").Select(System.IO.Path.GetFileNameWithoutExtension).Where(n => n!.Length > 7)
                .Select(n => $"3.{n![7..]}")
            : SafeDirectories(System.IO.Path.Combine(root, "lib")).Select(System.IO.Path.GetFileName)
                .Where(n => n!.StartsWith("python3.", StringComparison.Ordinal)).Select(n => n![6..]);
        return names.Where(v => ParseVersion(v) > new Version(0, 0)).MaxBy(ParseVersion);
    }

    private static IEnumerable<string> SafeFiles(string folder, string pattern)
    {
        try
        {
            return Directory.Exists(folder) ? Directory.EnumerateFiles(folder, pattern).ToList() : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>"3.13.1.final.0" (version_info of pyvenv.cfg) -> "3.13.1".</summary>
    private static string? Shorten(string? version) =>
        version is null ? null : string.Join('.', version.Split('.').TakeWhile(p => p.All(char.IsDigit)).Take(3));

    private static Version ParseVersion(string? version) =>
        System.Version.TryParse(Shorten(version) is { } v && v.Contains('.') ? v : "0.0", out Version? parsed) ? parsed : new Version(0, 0);

    // numpy-2.3.4.dist-info, scikit_image-0.25.2.dist-info, numpy-1.26.4-py3.12.egg-info
    [GeneratedRegex(@"^(?<name>[A-Za-z0-9_.\-]+?)-(?<version>\d[^-]*?)(-py[\d.]+)?\.(dist|egg)-info$")]
    private static partial Regex MetadataFolder();
}
