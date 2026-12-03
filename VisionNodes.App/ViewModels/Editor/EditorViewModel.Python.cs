using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using VisionNodes.App.Services;
using VisionNodes.App.ViewModels.Parameters;
using VisionNodes.Core.Nodes.Scripting;
using VisionNodes.Core.Scripting;

namespace VisionNodes.App.ViewModels.Editor;

/// <summary>
/// Python nodes in the editor: their large code editor window, and the isolation badge - how the code of every Python
/// node runs (AppContainer, bubblewrap, no sandbox, not set up...), shown where the code is, not only in Tools > Python
/// nodes.
/// </summary>
/// <remarks>
/// The isolation is app-wide (one interpreter, one sandbox), so it is worked out ONCE per change of Python's setup and
/// handed to every Python node - not by each node for itself: on Windows it reads folder permissions.
/// </remarks>
public partial class EditorViewModel
{
    private PythonIsolation _pythonIsolation = PythonIsolation.Of(null);
    private readonly IPythonCodeWindowService _pythonCode;

    /// <summary>The "Open editor..." button of a Python node's code: the large editor window, modal.</summary>
    private async Task OpenPythonCodeEditorAsync(NodeViewModel node, CodeParameterViewModel code)
    {
        // find: an example with other ports rebuilds the node's ViewModel - the editor follows it by the node's id.
        using var editor = new PythonCodeEditorViewModel(node, code, id => Nodes.FirstOrDefault(n => n.Node.Id == id));
        await _pythonCode.ShowAsync(editor);
    }

    /// <summary>Called once from the constructor: the current state, then every change.</summary>
    private void WatchPythonSetup()
    {
        if (PythonNode.Runtime is { } runtime)
        {
            // No unsubscribing: the editor and the runtime both live as long as the app. Changed may come from a
            // background thread (the interpreter is checked there at start): the nodes are updated on the UI thread.
            runtime.Changed += (_, _) => Dispatcher.UIThread.Post(RefreshPythonIsolation);
        }
        _pythonIsolation = PythonIsolation.Of(PythonNode.Runtime);
    }

    private void RefreshPythonIsolation()
    {
        _pythonIsolation = PythonIsolation.Of(PythonNode.Runtime);
        // The nodes of the shown level; nodes of other levels get it when they are created (entering a group).
        foreach (NodeViewModel node in Nodes.Where(n => n.IsPython))
        {
            node.Isolation = _pythonIsolation;
        }
    }
}
