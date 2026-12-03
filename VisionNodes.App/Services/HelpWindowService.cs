using Avalonia.Controls;
using VisionNodes.App.ViewModels;
using VisionNodes.App.Views;
using VisionNodes.Core.Registry;

namespace VisionNodes.App.Services;

/// <summary>Opens the help, as seen by ViewModels.</summary>
public interface IHelpService
{
    /// <summary>Shows the page of <paramref name="node"/> (null = "Getting started").</summary>
    void Show(NodeDescriptor? node);

    /// <summary>Shows a general page by its id (e.g. HelpPage.PythonSecurityId).</summary>
    void ShowPage(string pageId);
}

/// <summary>
/// Keeps ONE help window: the first request opens it, later requests only switch the page and bring it
/// to the front. Closing the window forgets it, the next request opens a new one.
/// </summary>
public sealed class HelpWindowService(Window owner, NodeRegistry registry) : IHelpService
{
    private HelpWindow? _window;
    private HelpViewModel? _viewModel;

    public void Show(NodeDescriptor? node)
    {
        // Pages are parsed once and kept (HelpPage caches them), so keeping the ViewModel is cheap.
        _viewModel ??= new HelpViewModel(registry);
        _viewModel.Show(node);
        Open();
    }

    public void ShowPage(string pageId)
    {
        _viewModel ??= new HelpViewModel(registry);
        _viewModel.ShowPage(pageId);
        Open();
    }

    private void Open()
    {
        if (_window is null)
        {
            _window = new HelpWindow { DataContext = _viewModel };
            _window.Closed += (_, _) => _window = null;
            // Show(owner): non-modal, but OWNED by the main window - it stays above it and closes with it.
            _window.Show(owner);
        }
        else
        {
            _window.Activate(); // already open: bring it to the front
        }
    }
}
