using Avalonia.Controls;
using VisionNodes.App.ViewModels;
using VisionNodes.App.Views;

namespace VisionNodes.App.Services;

/// <summary>Opens the training window, as seen by ViewModels.</summary>
public interface ITrainingWindowService
{
    /// <summary>Is a training window open? (One at a time: two trainings would fight over the graphics card.)</summary>
    bool IsOpen { get; }

    /// <summary>Brings the open window to the front.</summary>
    void Activate();

    /// <summary>Shows the window - not modal: the editor stays usable while the model trains.</summary>
    void Show(TrainingViewModel viewModel);
}

/// <summary>Avalonia implementation of <see cref="ITrainingWindowService"/>.</summary>
/// <param name="owner">The main window: the training window stays above it and closes with it (which stops the training).</param>
public sealed class TrainingWindowService(Window owner) : ITrainingWindowService
{
    private TrainingWindow? _window;

    public bool IsOpen => _window is not null;

    public void Activate() => _window?.Activate();

    public void Show(TrainingViewModel viewModel)
    {
        _window = new TrainingWindow { DataContext = viewModel };
        TrainingWindow window = _window;
        // The confirmation of a pip command appears over THIS window (not behind it, over the main window).
        viewModel.Confirm = async (title, message, confirmText) =>
            await new ConfirmDialog(title, message, confirmText).ShowDialog<bool?>(window) == true;
        _window.Closed += (_, _) => _window = null;
        _window.Show(owner);
    }
}
