using Avalonia;
using System;
using System.IO;
using VisionNodes.App.Services;
using VisionNodes.Core.IO;

namespace VisionNodes.App;

sealed class Program
{
    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static void Main(string[] args)
    {
        AppLog.Start(); // first of all: from here on every crash ends up in the log file
        LeaveStartFolder(args);
        try
        {
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
            AppLog.Info("Closed normally");
        }
        catch (Exception ex)
        {
            AppLog.Error("The application stopped with an error", ex);
            throw; // logged, but the process still ends with the error
        }
    }

    /// <summary>
    /// Makes the project's path in <paramref name="args"/> absolute and moves to the app's own folder. A double-click on
    /// a project can start the app in the project's folder, and a file lying there must not be picked up by a program or
    /// library that searches the current folder (<see cref="Programs"/>).
    /// </summary>
    private static void LeaveStartFolder(string[] args)
    {
        try
        {
            if (args is [{ Length: > 0 } path, ..])
            {
                args[0] = Path.GetFullPath(path);
            }
            Environment.CurrentDirectory = AppContext.BaseDirectory;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException or UnauthorizedAccessException)
        {
            AppLog.Error("The start folder could not be left", ex); // the app works from there too
        }
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
#if DEBUG
            .WithDeveloperTools()
#endif
            .WithInterFont()
            .LogToTrace();
}
