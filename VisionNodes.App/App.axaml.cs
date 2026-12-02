using System;
using System.IO;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using VisionNodes.App.Services;
using VisionNodes.App.ViewModels;
using VisionNodes.App.Views;
using VisionNodes.Core.Registry;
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

    // Called once Avalonia is ready: the place to create the main window.
    public override void OnFrameworkInitializationCompleted()
    {
        // "Lifetime" = how the app lives on this platform. Desktop: classic windows, the app ends
        // when the main window closes. (Mobile/browser have a single view instead.)
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // Composition root: the one place where concrete classes are created and wired.
            // The window comes first because the dialog service needs it (dialogs need an owner).
            var window = new MainWindow();
            NodeRegistry registry = NodeRegistry.CreateDefault();
            window.DataContext = new MainViewModel(registry, new FileDialogService(window),
                new MessageDialogService(window), new BatchWindowService(window), new HelpWindowService(window, registry),
                new RecentProjectsStore(), new ClipboardService(window),
                // The user's own templates: in the per-user settings folder (next to the recent projects list),
                // NOT with the program - built-in templates are part of the program, own ones are the user's data.
                new UserTemplateStore(Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VisionNodes", "Templates")),
                new TemplateDialogService(window), new CompareWindowService(window), new PythonExportWindowService(window));
            desktop.MainWindow = window;
        }

        base.OnFrameworkInitializationCompleted();
    }
}
