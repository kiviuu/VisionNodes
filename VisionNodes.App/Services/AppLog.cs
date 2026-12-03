using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace VisionNodes.App.Services;

/// <summary>
/// The application's log file: errors and the facts needed to understand them (version, system, OpenCV), one file per
/// day in the per-user settings folder, the last <see cref="DaysKept"/> days kept.
/// </summary>
/// <remarks>
/// <para>
/// A small static class instead of a logging library (Serilog, Microsoft.Extensions.Logging): the app needs one file and
/// three levels - a NuGet package would be more code to understand than this. Static, because errors happen anywhere,
/// also where no service can be passed in (the global exception handlers, startup before any window exists).
/// </para>
/// <para>
/// Thread-safe: batch runs and evaluations report from background threads, so every write takes the lock - one line
/// never interleaves with another. A file that cannot be written is ignored: the log must never crash the app.
/// </para>
/// <para>Local only: nothing is sent anywhere. Users attach the file to a bug report themselves (Help > Open log folder).</para>
/// </remarks>
public static class AppLog
{
    /// <summary>How many days of log files are kept.</summary>
    public const int DaysKept = 14;

    private static readonly object Gate = new();

    /// <summary>%AppData%/VisionNodes/logs (Windows), ~/.config/VisionNodes/logs (Linux), ~/Library/Application Support/... (macOS).</summary>
    public static string Folder { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VisionNodes", "logs");

    public static void Info(string message) => Write("INFO", message, null);

    public static void Warning(string message, Exception? exception = null) => Write("WARN", message, exception);

    public static void Error(string message, Exception? exception = null) => Write("ERROR", message, exception);

    /// <summary>
    /// Once, at the very start: removes old files, writes what the session runs on, and catches what nobody else does -
    /// an exception that ends the process, and one in a Task that nobody awaited.
    /// </summary>
    public static void Start()
    {
        RemoveOldFiles();
        Info($"{AppInfo.Name} {AppInfo.Version} started on {RuntimeInformation.OSDescription} " +
             $"({RuntimeInformation.OSArchitecture}), {RuntimeInformation.FrameworkDescription}");

        // The process is about to end: the last chance to write down why.
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Error($"Unhandled exception - the application {(e.IsTerminating ? "is closing" : "continues")}", e.ExceptionObject as Exception);

        // A Task that failed and was never awaited: no crash (since .NET 4.5), but the error would be lost silently.
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Error("Exception in a background task that nobody awaited", e.Exception);
            e.SetObserved();
        };
    }

    private static void Write(string level, string message, Exception? exception)
    {
        DateTime now = DateTime.Now;
        string text = $"{now:yyyy-MM-dd HH:mm:ss.fff} [{level}] (thread {Environment.CurrentManagedThreadId}) {message}";
        if (exception is not null)
        {
            text += Environment.NewLine + exception; // ToString(): type, message, stack trace, inner exceptions
        }
        Trace.WriteLine(text); // also in the IDE's output window while debugging
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Folder);
                File.AppendAllText(Path.Combine(Folder, $"visionnodes-{now:yyyy-MM-dd}.log"), text + Environment.NewLine);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A full disk or a read-only profile: the app goes on without its log.
        }
    }

    private static void RemoveOldFiles()
    {
        try
        {
            if (!Directory.Exists(Folder))
            {
                return;
            }
            DateTime limit = DateTime.Now.AddDays(-DaysKept);
            foreach (FileInfo file in new DirectoryInfo(Folder).EnumerateFiles("visionnodes-*.log")
                         .Where(f => f.LastWriteTime < limit))
            {
                file.Delete();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Old files stay; they are only a few kilobytes.
        }
    }
}
