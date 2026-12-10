using System.Threading.Tasks;
using Avalonia.Controls;
using VisionNodes.App.ViewModels;
using VisionNodes.App.Views;
using VisionNodes.Core.Settings;

namespace VisionNodes.App.Services;

/// <summary>Opens Tools > Settings (the ViewModel must not create windows itself).</summary>
public interface ISettingsWindowService
{
    /// <summary>Shows the window modally; completes when it is closed.</summary>
    Task ShowAsync();
}

/// <summary>
/// Modal: Save puts the whole set in force at once, and nothing should be computed with a half-edited set in the
/// meantime anyway.
/// </summary>
public sealed class SettingsWindowService(Window owner, AppLimitsStore limits, IHelpService help) : ISettingsWindowService
{
    public Task ShowAsync() =>
        // The computer as it is now: the free disk space has changed since the start.
        new SettingsWindow { DataContext = new SettingsViewModel(limits, help, Workstation.Current()) }.ShowDialog(owner);
}
