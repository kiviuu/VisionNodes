using System.Threading.Tasks;
using Avalonia.Controls;
using VisionNodes.App.ViewModels;
using VisionNodes.App.Views;

namespace VisionNodes.App.Services;

/// <summary>Opens the code editor window of a Python node (the ViewModel must not create windows itself).</summary>
public interface IPythonCodeWindowService
{
    /// <summary>Shows the editor and returns when it is closed.</summary>
    Task ShowAsync(PythonCodeEditorViewModel editor);
}

/// <summary>Avalonia implementation of <see cref="IPythonCodeWindowService"/>.</summary>
/// <param name="owner">The main window.</param>
public sealed class PythonCodeWindowService(Window owner) : IPythonCodeWindowService
{
    // Modal (ShowDialog): while it is open the node's ViewModels cannot be replaced under it (undo, another level,
    // a changed signature) - see PythonCodeEditorViewModel. The graph is still computed and shown behind it.
    public Task ShowAsync(PythonCodeEditorViewModel editor) => new PythonCodeWindow { DataContext = editor }.ShowDialog(owner);
}
