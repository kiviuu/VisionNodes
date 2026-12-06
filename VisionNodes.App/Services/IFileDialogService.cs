using System.Threading.Tasks;

namespace VisionNodes.App.Services;

/// <summary>
/// File dialogs as seen by ViewModels.
/// </summary>
/// <remarks>
/// In Avalonia a dialog is opened through the StorageProvider of a TopLevel (window).
/// A ViewModel must not know about windows (it would become untestable and tied to one view),
/// so it gets this small interface instead; the implementation lives next to the views.
/// </remarks>
public interface IFileDialogService
{
    /// <summary>Asks the user for an image file. Returns its full path, or null when cancelled.</summary>
    Task<string?> OpenImageAsync();

    /// <summary>A video file (Video node); null = cancelled.</summary>
    Task<string?> OpenVideoAsync();

    /// <summary>An .onnx model (YOLO detector). Null if cancelled.</summary>
    Task<string?> OpenModelAsync();

    /// <summary>Asks the user for a folder. Returns its full path, or null when cancelled.</summary>
    Task<string?> PickFolderAsync();

    /// <summary>Asks for a VisionNodes project to open. Returns its full path, or null when cancelled.</summary>
    Task<string?> OpenProjectAsync();

    /// <summary>Asks where to save the project. Returns the full path, or null when cancelled.</summary>
    Task<string?> SaveProjectAsync(string suggestedFileName);

    /// <summary>Asks where to export an image (the extension chooses the format). Null when cancelled.</summary>
    Task<string?> SaveImageAsync(string suggestedFileName);

    /// <summary>Where to save a CSV table (a sweep's results); null = cancelled.</summary>
    Task<string?> SaveCsvAsync(string suggestedFileName);

    /// <summary>Where to save a video (a camera recording); the extension chooses the format. Null = cancelled.</summary>
    Task<string?> SaveVideoAsync(string suggestedFileName);

    /// <summary>Picks a Python executable for Python nodes; null when cancelled.</summary>
    Task<string?> OpenPythonInterpreterAsync();

    /// <summary>Where to save an exported Python script (*.py); null = cancelled.</summary>
    Task<string?> SavePythonAsync(string suggestedFileName);

    /// <summary>Where to save a pack of Python nodes (*.vnnodes); null = cancelled.</summary>
    Task<string?> SavePythonNodePackAsync(string suggestedFileName);

    /// <summary>A pack of Python nodes (*.vnnodes) to import; null = cancelled.</summary>
    Task<string?> OpenPythonNodePackAsync();
}
