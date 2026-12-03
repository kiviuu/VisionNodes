using System.IO;
using System.Linq;
using Avalonia.Controls;
using VisionNodes.App.ViewModels;
using VisionNodes.App.Views;
using VisionNodes.Core.Scripting;

namespace VisionNodes.App.Services;

/// <summary>Opens Tools > Python nodes (the ViewModel must not create windows itself).</summary>
public interface IPythonSettingsWindowService
{
    void Show();
}

/// <summary>
/// Keeps ONE settings window, like the help: a second request brings the open one to the front. Non-modal, so the help
/// page about the risks (opened from it) can be read next to it.
/// </summary>
public sealed class PythonSettingsWindowService(Window owner, PythonRuntime runtime, IHelpService help, IRecentProjectsStore recentProjects)
    : IPythonSettingsWindowService
{
    private PythonSettingsWindow? _window;

    public void Show()
    {
        if (_window is not null)
        {
            _window.Activate();
            return;
        }
        var window = new PythonSettingsWindow();
        // The file picker, the clipboard and the confirmation belong to THIS window (dialogs over the settings, not
        // behind them over the main window).
        var viewModel = new PythonSettingsViewModel(runtime, new FileDialogService(window), new ClipboardService(window), help,
            async (title, message, confirmText) => await new ConfirmDialog(title, message, confirmText).ShowDialog<bool?>(window) == true,
            // A venv usually sits next to the project it is for (PyCharm's habit): the recent projects' folders are searched too.
            recentProjects.Load().Select(Path.GetDirectoryName).OfType<string>().Distinct().ToList());
        window.DataContext = viewModel;
        window.Closed += (_, _) =>
        {
            viewModel.Dispose(); // stop listening to the runtime, which lives as long as the app
            _window = null;
        };
        _window = window;
        window.Show(owner);
    }
}
