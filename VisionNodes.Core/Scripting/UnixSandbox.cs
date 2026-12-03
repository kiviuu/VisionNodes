using System.Diagnostics;
using System.Text;

namespace VisionNodes.Core.Scripting;

/// <summary>
/// The system sandboxes of Linux and macOS: the worker's command is wrapped in bubblewrap (Linux) or sandbox-exec
/// (macOS) when they are available.
/// </summary>
/// <remarks>
/// <para>
/// Linux - bubblewrap (the sandbox of Flatpak): new namespaces with NO network, the whole system mounted read-only,
/// /home, /root, /tmp, /mnt and /media replaced by empty in-memory folders (the user's files are not there at all), the
/// Python installation and the worker's folder mounted back. The worker dies with the app (--die-with-parent). Needs
/// the bwrap program; some distributions also restrict unprivileged user namespaces.
/// </para>
/// <para>
/// macOS - sandbox-exec with a profile: no network, no new processes, writes only into the worker's folder, nothing
/// read from /Users or /Volumes except the Python installation. sandbox-exec is deprecated by Apple but still works
/// and is what many tools use; it has no replacement for command-line programs.
/// </para>
/// </remarks>
internal static class UnixSandbox
{
    private static readonly Lazy<string?> Bubblewrap = new(FindBubblewrap);

    /// <summary>A working bwrap (found on PATH and able to create its namespaces here), or null.</summary>
    public static string? BubblewrapPath => OperatingSystem.IsLinux() ? Bubblewrap.Value : null;

    public const string SandboxExec = "/usr/bin/sandbox-exec";

    public static bool MacSandboxAvailable => OperatingSystem.IsMacOS() && File.Exists(SandboxExec);

    /// <summary>The command that runs Python inside bubblewrap.</summary>
    public static (string Executable, List<string> Arguments) WrapInBubblewrap(string bwrap, string python, IEnumerable<string> pythonArguments,
        string work, PythonInterpreter interpreter)
    {
        var arguments = new List<string>
        {
            "--die-with-parent", "--new-session", "--unshare-all", // all namespaces, network included: no network at all
            "--ro-bind", "/", "/", "--dev", "/dev", "--proc", "/proc"
        };
        // The user's (and other users') files and every temp folder: replaced by empty folders.
        string[] hidden = ["/home", "/root", "/tmp", "/var/tmp", "/mnt", "/media", "/run/media"];
        foreach (string folder in hidden.Where(Directory.Exists))
        {
            arguments.AddRange(["--tmpfs", folder]);
        }
        string? home = Environment.GetEnvironmentVariable("HOME");
        if (!string.IsNullOrEmpty(home) && home != "/" && Directory.Exists(home) && !hidden.Any(h => Inside(home, h)))
        {
            arguments.AddRange(["--tmpfs", home]);
            hidden = [.. hidden, home];
        }
        // Python (if it lives in a hidden place, e.g. a venv in the home folder) comes back read-only, the worker's
        // folder writable.
        foreach (string folder in PythonFolders(interpreter, python).Where(f => hidden.Any(h => Inside(f, h))))
        {
            arguments.AddRange(["--ro-bind", folder, folder]);
        }
        arguments.AddRange(["--bind", work, work, "--chdir", work, "--", python]);
        arguments.AddRange(pythonArguments);
        return (bwrap, arguments);
    }

    /// <summary>The command that runs Python under sandbox-exec with VisionNodes' profile.</summary>
    public static (string Executable, List<string> Arguments) WrapInMacSandbox(string python, IEnumerable<string> pythonArguments,
        string work, PythonInterpreter interpreter)
    {
        string Paths(IEnumerable<string> folders) =>
            string.Join(" ", folders.SelectMany(Aliases).Distinct().Select(f => $"(subpath \"{Escape(f)}\")"));
        string writable = Paths([work]);
        string readable = Paths(PythonFolders(interpreter, python).Append(work));
        var profile = new StringBuilder()
            .AppendLine("(version 1)")
            .AppendLine("(allow default)")
            .AppendLine("(deny network*)")
            .AppendLine("(deny process-fork)")
            .AppendLine($"(deny file-write* (require-not (require-any {writable} (literal \"/dev/null\") (literal \"/dev/zero\") (literal \"/dev/tty\") (literal \"/dev/dtracehelper\"))))")
            .AppendLine($"(deny file-read* (require-all (require-any (subpath \"/Users\") (subpath \"/Volumes\")) (require-not (require-any {readable}))))");
        var arguments = new List<string> { "-p", profile.ToString(), python };
        arguments.AddRange(pythonArguments);
        return (SandboxExec, arguments);
    }

    /// <summary>Folders the interpreter must read: its installation, its venv, the venv's packages, the executable's folder.</summary>
    private static IEnumerable<string> PythonFolders(PythonInterpreter interpreter, string python) =>
        new[] { interpreter.BasePrefix, interpreter.Prefix, Path.GetDirectoryName(python) ?? "" }
            .Concat(interpreter.ExtraSitePackages)
            .Where(f => !string.IsNullOrEmpty(f) && Directory.Exists(f))
            .Select(Path.GetFullPath)
            .Distinct();

    /// <summary>A path and its other spelling: on macOS /var, /tmp and /etc are links into /private.</summary>
    private static IEnumerable<string> Aliases(string path)
    {
        yield return path;
        foreach (string link in new[] { "/var/", "/tmp/", "/etc/" })
        {
            if (path.StartsWith(link, StringComparison.Ordinal))
            {
                yield return "/private" + path;
            }
            else if (path.StartsWith("/private" + link, StringComparison.Ordinal))
            {
                yield return path["/private".Length..];
            }
        }
    }

    private static string Escape(string path) => path.Replace("\\", "\\\\").Replace("\"", "\\\"");

    private static bool Inside(string path, string folder) =>
        path == folder || path.StartsWith(folder.TrimEnd('/') + "/", StringComparison.Ordinal);

    private static string? FindBubblewrap()
    {
        string? found = (Environment.GetEnvironmentVariable("PATH") ?? "/usr/bin:/bin")
            .Split(':', StringSplitOptions.RemoveEmptyEntries)
            .Select(dir => Path.Combine(dir, "bwrap"))
            .FirstOrDefault(File.Exists);
        if (found is null)
        {
            return null;
        }
        try
        {
            // Present is not enough: user namespaces may be switched off (or restricted by AppArmor).
            var start = new ProcessStartInfo(found) { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true };
            foreach (string argument in new[] { "--unshare-all", "--die-with-parent", "--ro-bind", "/", "/", "--", "/bin/sh", "-c", "exit 0" })
            {
                start.ArgumentList.Add(argument);
            }
            using Process? process = Process.Start(start);
            if (process is null || !process.WaitForExit(10_000))
            {
                process?.Kill();
                return null;
            }
            return process.ExitCode == 0 ? found : null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return null;
        }
    }
}
