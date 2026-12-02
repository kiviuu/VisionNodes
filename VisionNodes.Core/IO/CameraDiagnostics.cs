using OpenCvSharp;

namespace VisionNodes.Core.IO;

/// <summary>
/// Explains a camera that does not work: which cameras do open, and where the system's camera permission is.
/// </summary>
/// <remarks>
/// <para>
/// OpenCV has no way to LIST cameras or to ask about permissions: a camera is only an index, and a failed open
/// looks the same whether the device is missing, busy or forbidden. So the explanation is built from what can be
/// found out: other indexes are tried (only after a failure - opening a camera switches its light on for a moment),
/// on Linux the device files are listed and checked, and the permission hint names the setting of the system.
/// </para>
/// <para>The result is remembered for a while: a node that fails again must not make every camera blink again.</para>
/// </remarks>
public static class CameraDiagnostics
{
    /// <summary>The indexes tried when a camera fails: enough for a laptop camera plus a few USB ones.</summary>
    public const int ProbedDevices = 5;

    private static readonly TimeSpan Remembered = TimeSpan.FromSeconds(30);
    private static readonly object Gate = new();
    private static readonly Dictionary<int, (long Time, string Text)> Recent = new();

    /// <summary>What to tell the user about camera <paramref name="device"/>, which just failed (one or more sentences).</summary>
    public static string Explain(int device)
    {
        lock (Gate)
        {
            if (Recent.TryGetValue(device, out var recent) && Environment.TickCount64 - recent.Time < Remembered.TotalMilliseconds)
            {
                return recent.Text;
            }
        }
        string text = OperatingSystem.IsLinux()
            ? DescribeLinux(device, LinuxDevices())
            : Describe(device, ProbeOthers(device), PermissionHint());
        lock (Gate)
        {
            Recent[device] = (Environment.TickCount64, text);
        }
        return text;
    }

    /// <summary>The message for Windows / macOS: the cameras that opened instead, then the permission hint.</summary>
    /// <param name="others">Other indexes that opened (the failed one is not among them).</param>
    public static string Describe(int device, IReadOnlyList<int> others, string permissionHint)
    {
        string found = others.Count switch
        {
            0 => $"No other camera opens either (tried {Range()}).",
            1 => $"Camera {others[0]} does open - is that the one you mean? (Set Camera to {others[0]}.)",
            _ => $"These cameras do open: {string.Join(", ", others)} - set Camera to one of them."
        };
        return $"{found} {permissionHint}";
    }

    /// <summary>
    /// Linux: the device files say exactly what exists and whether this user may open it (/dev/videoN belongs to the
    /// "video" group). A camera often has two files - picture and metadata - so not every file is a camera.
    /// </summary>
    /// <param name="files">Device number -> whether this user may open it.</param>
    public static string DescribeLinux(int device, IReadOnlyDictionary<int, bool> files)
    {
        if (files.Count == 0)
        {
            return "No camera device exists (/dev/video* is empty): is the camera connected?";
        }
        if (files.TryGetValue(device, out bool allowed) && !allowed)
        {
            return $"/dev/video{device} exists, but this user may not open it: add the user to the 'video' group " +
                   "(sudo usermod -aG video $USER) and log in again.";
        }
        string list = string.Join(", ", files.Keys.Order());
        return files.ContainsKey(device)
            ? $"/dev/video{device} exists but delivers no picture - it may be a metadata device; try the others: {list}. " +
              "Or another application is using the camera."
            : $"There is no /dev/video{device}. Camera devices: {list}.";
    }

    /// <summary>Where the system keeps the camera permission (Windows, macOS).</summary>
    public static string PermissionHint() =>
        OperatingSystem.IsWindows()
            ? "If the camera is connected and no other application uses it, check Settings > Privacy & security > Camera: " +
              "camera access and 'Let desktop apps access your camera' must be on."
            : OperatingSystem.IsMacOS()
                ? "macOS asks for permission the first time: allow it, then switch Live off and on. Later it is in " +
                  "System Settings > Privacy & Security > Camera (for VisionNodes, or for the terminal it was started from)."
                : "Check that the camera is connected and not used by another application.";

    private static string Range() => $"0-{ProbedDevices - 1}";

    /// <summary>Opens the other indexes for a moment. Slow-ish (each open can take a second), so only after a failure.</summary>
    private static IReadOnlyList<int> ProbeOthers(int failed)
    {
        var found = new List<int>();
        for (int device = 0; device < ProbedDevices; device++)
        {
            if (device == failed)
            {
                continue;
            }
            try
            {
                using var capture = new VideoCapture(device);
                if (capture.IsOpened())
                {
                    found.Add(device);
                }
            }
            catch (Exception ex) when (ex is OpenCVException or OpenCvSharpException)
            {
                // A backend that throws instead of returning "not opened": the same answer.
            }
        }
        return found;
    }

    /// <summary>/dev/videoN files: the number and whether this user may open the file (read access).</summary>
    private static Dictionary<int, bool> LinuxDevices()
    {
        var devices = new Dictionary<int, bool>();
        if (!Directory.Exists("/dev"))
        {
            return devices;
        }
        foreach (string path in Directory.EnumerateFiles("/dev", "video*"))
        {
            if (!int.TryParse(Path.GetFileName(path)["video".Length..], out int number))
            {
                continue;
            }
            try
            {
                using FileStream stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                devices[number] = true;
            }
            catch (UnauthorizedAccessException)
            {
                devices[number] = false;
            }
            catch (Exception ex) when (ex is IOException or NotSupportedException)
            {
                devices[number] = true; // busy (or not openable as a stream), but allowed
            }
        }
        return devices;
    }
}
