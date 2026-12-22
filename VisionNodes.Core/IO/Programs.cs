namespace VisionNodes.Core.IO;

/// <summary>Starting other programs without running something that merely lies in the current folder.</summary>
/// <remarks>
/// The current folder can be the folder of a project someone else sent. Windows looks there first for a program given by
/// its name alone, and Python imports modules from there ("python -c", "python -m pip"): a file named nvidia-smi.exe or
/// json.py next to the project would run.
/// </remarks>
public static class Programs
{
    /// <summary>
    /// The working folder for a program that needs none: one that always exists and that only the system can write to.
    /// </summary>
    public static string NeutralFolder => OperatingSystem.IsWindows() ? Environment.SystemDirectory : "/";

    /// <summary>
    /// The full path of a program: in one of <paramref name="folders"/>, else in PATH; null when it is not there.
    /// Unlike the system's own search never in the current folder, also not through a relative PATH entry.
    /// </summary>
    /// <param name="name">Without ".exe".</param>
    public static string? Find(string name, params IEnumerable<string> folders) =>
        FindIn(name, folders.Concat((Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)));

    /// <summary>The same in these folders only.</summary>
    public static string? FindIn(string name, IEnumerable<string> folders)
    {
        string file = OperatingSystem.IsWindows() ? name + ".exe" : name;
        return folders.Select(f => f.Trim().Trim('"')).Where(Path.IsPathFullyQualified)
            .Select(f => Path.Combine(f, file)).FirstOrDefault(File.Exists);
    }
}
