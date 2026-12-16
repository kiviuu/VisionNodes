using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using VisionNodes.App.Services;
using VisionNodes.App.ViewModels;
using VisionNodes.App.Views;
using VisionNodes.Core.Nodes.Scripting;
using VisionNodes.Core.IO;
using VisionNodes.Core.Registry;
using VisionNodes.Core.Scripting;
using VisionNodes.Core.Settings;
using VisionNodes.Core.Templates;

namespace VisionNodes.App;

public partial class App : Application
{
    // Loads App.axaml (theme, global styles, data templates). The XAML is compiled into the
    // assembly at build time; this call just runs the generated code.
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    /// <summary>The splash screen stays at least this long, so it does not just flash on a fast start.</summary>
    private static readonly TimeSpan SplashMinimum = TimeSpan.FromMilliseconds(1500);

    // Called once Avalonia is ready: the place to create the main window.
    public override void OnFrameworkInitializationCompleted()
    {
        // Desktop: classic windows; the app ends when the main window closes.
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // An exception in UI code (an event handler, a binding, a dispatcher job) that nothing caught. It is only
            // logged: whether the app survives it stays Avalonia's decision (Handled is not set).
            Dispatcher.UIThread.UnhandledException += (_, e) => AppLog.Error("Unhandled exception on the UI thread", e.Exception);
            // The stored theme first: every window, the splash included, opens in it.
            // One settings file, shared: the theme and the limits each keep their own section in it.
            var settings = new SettingsFile(SettingsFolder);
            var themes = new ThemeService(settings);
            themes.ApplyStored();
            // The limits of Tools > Settings: read once, before anything that uses them is created.
            var limits = new AppLimitsStore(settings, Workstation.Current());
            if (limits.LoadProblem is { } problem)
            {
                AppLog.Warning(problem);
            }
            var splash = new SplashWindow();
            splash.Show();
            // Not awaited: this method must return for Avalonia to start its message loop - which is what draws
            // the splash at all. The rest continues on the UI thread, step by step (see ShowMainWindowAsync).
            _ = ShowMainWindowAsync(desktop, splash, themes, limits);
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>
    /// Builds the main window while the splash is on screen, then swaps them - after <see cref="SplashMinimum"/> at
    /// the earliest, so a fast start does not just flash the splash.
    /// </summary>
    /// <remarks>
    /// Creating the main window is heavy (node registry, OpenCV's native library, templates) and runs on the UI
    /// thread, which also draws the splash. So first the dispatcher is given a turn at Background priority - lower
    /// than layout and rendering, so by then the splash has been drawn - and only then the work starts.
    /// </remarks>
    private static async Task ShowMainWindowAsync(IClassicDesktopStyleApplicationLifetime desktop, SplashWindow splash,
        ThemeService themes, AppLimitsStore limits)
    {
        try
        {
            Task minimum = Task.Delay(SplashMinimum);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            PythonRuntime python = StartPythonRuntime(desktop);
            ApplyLimits(limits, python);
            MainWindow window = CreateMainWindow(python, themes, limits);
            var main = (MainViewModel)window.DataContext!;
            AutosaveService? autosave = StartAutosave(desktop, main, limits);
            AppLog.Info($"OpenCV {OpenCvSharp.Cv2.GetVersionString()} loaded");
            await minimum;
            desktop.MainWindow = window;
            window.Show();
            splash.Close();
            if (autosave is not null)
            {
                await OfferRecoveryAsync(autosave, main);
            }
            await OpenStartupProjectAsync(desktop.Args, main);
        }
        catch (Exception ex)
        {
            // Nothing could be shown: say why (console and log file) and end, instead of leaving the splash up forever.
            Console.Error.WriteLine(ex);
            AppLog.Error("The main window could not be created", ex);
            splash.Close();
            desktop.Shutdown(1);
        }
    }

    /// <summary>
    /// The setup of Python nodes, one for the whole app. The stored interpreter is examined in the background (Python
    /// imports numpy - seconds, not for the splash to wait on); its workers end with the app.
    /// </summary>
    private static PythonRuntime StartPythonRuntime(IClassicDesktopStyleApplicationLifetime desktop)
    {
        var python = new PythonRuntime(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VisionNodes"));
        desktop.Exit += (_, _) => python.Dispose();
        PythonNode.Runtime = python; // nodes are created without arguments: they find the setup here
        foreach (string? problem in new[] { python.SettingsProblem, python.Trust.LoadProblem })
        {
            if (problem is not null)
            {
                AppLog.Warning($"Python nodes: {problem}");
            }
        }
        _ = Task.Run(() =>
        {
            python.Initialize();
            PythonSettingsViewModel.LogState(python);
        });
        return python;
    }

    /// <summary>
    /// The limits that parts living as long as the app take (ONNX models kept, the Python workers) - now and after every
    /// Save in Tools > Settings. The editor, batch and sweep read theirs themselves (MainViewModel), autosave too.
    /// </summary>
    private static void ApplyLimits(AppLimitsStore limits, PythonRuntime python)
    {
        void Apply()
        {
            AppLimits current = limits.Current;
            OnnxNetworks.MaxFiles = current[AppLimits.OnnxModelsKept];
            // Only the limits change: the sandbox and the guard stay as the runtime has them.
            python.ChangeLimits(current.ApplyTo(python.Options), current[AppLimits.PythonWorkers]);
        }
        Apply();
        limits.Changed += (_, _) => Apply();
    }

    /// <summary>
    /// Backups of unsaved work, next to the other per-user data. Ended at a normal exit (the backup is deleted then);
    /// a crash skips that, which is exactly how the next start knows there is something to recover.
    /// </summary>
    private static AutosaveService? StartAutosave(IClassicDesktopStyleApplicationLifetime desktop, MainViewModel main, AppLimitsStore limits)
    {
        AutosaveService? autosave = AutosaveService.TryStart(main, Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VisionNodes", "Autosave"),
            TimeSpan.FromSeconds(limits.Current[AppLimits.AutosaveSeconds]));
        if (autosave is not null)
        {
            desktop.Exit += (_, _) => autosave.Dispose();
            limits.Changed += (_, _) => autosave.Interval = TimeSpan.FromSeconds(limits.Current[AppLimits.AutosaveSeconds]);
        }
        return autosave;
    }

    /// <summary>
    /// After the main window is shown (the question needs an owner): the work an earlier run did not save. Its own
    /// try/catch - a problem here must not end the app the way a failed start does (the catch above shuts down).
    /// </summary>
    private static async Task OfferRecoveryAsync(AutosaveService autosave, MainViewModel main)
    {
        try
        {
            await main.OfferRecoveryAsync(autosave.FindOrphaned());
        }
        catch (Exception ex)
        {
            AppLog.Error("Offering the autosave backups failed", ex);
        }
    }

    /// <summary>
    /// "VisionNodes.App project.vnproj": the first argument is the project to open. Its own try/catch for the same
    /// reason as the recovery: a bad argument is logged, it does not end the app.
    /// </summary>
    private static async Task OpenStartupProjectAsync(string[]? args, MainViewModel main)
    {
        if (args is not [string path, ..] || string.IsNullOrWhiteSpace(path))
        {
            return;
        }
        try
        {
            await main.OpenFromCommandLineAsync(path);
        }
        catch (Exception ex)
        {
            main.Editor.StatusText = $"Cannot open {path}: {ex.Message}";
            AppLog.Error($"Opening the project from the command line failed: {path}", ex);
        }
    }

    /// <summary>The per-user settings folder: Windows %APPDATA%\VisionNodes, Linux ~/.config/VisionNodes, macOS ~/Library/Application Support/VisionNodes.</summary>
    private static string SettingsFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VisionNodes");

    private static MainWindow CreateMainWindow(PythonRuntime python, ThemeService themes, AppLimitsStore limits)
    {
        // Composition root: the one place where concrete classes are created and wired.
        // The window comes first because the dialog service needs it (dialogs need an owner).
        var window = new MainWindow();
        NodeRegistry registry = NodeRegistry.CreateDefault();
        var help = new HelpWindowService(window, registry);
        var recentProjects = new RecentProjectsStore(); // one help window, shared by the main window and the Python settings
        window.DataContext = new MainViewModel(registry, new FileDialogService(window),
            new MessageDialogService(window), new BatchWindowService(window), help,
            recentProjects, new ClipboardService(window),
            // The user's own templates: in the per-user settings folder (next to the recent projects list),
            // NOT with the program - built-in templates are part of the program, own ones are the user's data.
            new UserTemplateStore(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VisionNodes", "Templates")),
            new TemplateDialogService(window), new CompareWindowService(window), new PythonExportWindowService(window),
            new PythonSettingsWindowService(window, python, help, recentProjects), new PythonCodeWindowService(window),
            new DatasetReviewWindowService(window),
            // The user's saved Python nodes: their own folder next to the templates, for the same reason.
            new SavedPythonNodesViewModel(new PythonNodeLibrary(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VisionNodes", "PythonNodes")), registry),
            new SweepWindowService(window), new TrainingWindowService(window), themes, limits, new SettingsWindowService(window, limits, python, help));
        return window;
    }
}
