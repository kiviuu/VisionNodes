namespace VisionNodes.Core.Settings;

/// <summary>
/// What this computer has - the ranges of the limits in Tools > Settings follow it (see <see cref="AppLimits"/>):
/// 2 GB for one Python process is generous on an 8 GB laptop and modest on a 128 GB workstation.
/// </summary>
/// <param name="ProcessorCount">Logical processors (what the system schedules threads on).</param>
/// <param name="MemoryBytes">Physical memory (or the container's limit, which is what really counts there).</param>
/// <param name="FreeTempBytes">Free space on the drive of the temporary folder (Python's work folders are there); null when unknown.</param>
public sealed record Workstation(int ProcessorCount, long MemoryBytes, long? FreeTempBytes)
{
    /// <summary>Assumed when the system does not say (never seen on the supported systems, but a limit must not be 0).</summary>
    private const long UnknownMemory = 8L * 1024 * 1024 * 1024;

    /// <summary>Physical memory in MB (the unit of the memory limits).</summary>
    public long MemoryMB => MemoryBytes / (1024 * 1024);

    /// <summary>This computer, now. Cheap (no measurement): asked when the settings are loaded and when their window opens.</summary>
    public static Workstation Current()
    {
        // The GC knows the physical memory - or the container's limit, which is what really counts there - on every
        // system, without platform code (Windows' GlobalMemoryStatusEx, Linux' /proc/meminfo, macOS' sysctl).
        long memory = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        return new Workstation(Math.Max(1, Environment.ProcessorCount), memory > 0 ? memory : UnknownMemory, FreeTempSpace());
    }

    private static long? FreeTempSpace()
    {
        try
        {
            string? root = Path.GetPathRoot(Path.GetTempPath());
            return string.IsNullOrEmpty(root) ? null : new DriveInfo(root).AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null; // the limit then gets a fixed range (see AppLimits.PythonWorkFolder)
        }
    }
}
