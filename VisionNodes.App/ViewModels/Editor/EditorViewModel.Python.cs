using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using VisionNodes.App.Services;
using VisionNodes.App.ViewModels.Parameters;
using VisionNodes.Core.Nodes.Scripting;
using VisionNodes.Core.Scripting;

namespace VisionNodes.App.ViewModels.Editor;

/// <summary>
/// Python nodes in the editor: their large code editor window, the user's saved Python nodes (Save as Python node,
/// Tools > My Python nodes), and the isolation badge - how the code of every Python node runs (AppContainer,
/// bubblewrap, no sandbox, not set up...), shown where the code is, not only in Tools > Python nodes.
/// </summary>
/// <remarks>
/// The isolation is app-wide (one interpreter, one sandbox), so it is worked out ONCE per change of Python's setup and
/// handed to every Python node - not by each node for itself: on Windows it reads folder permissions.
/// </remarks>
public partial class EditorViewModel
{
    private PythonIsolation _pythonIsolation = PythonIsolation.Of(null);
    private readonly IPythonCodeWindowService _pythonCode;
    private readonly SavedPythonNodesViewModel _savedPythonNodes;
    private readonly IPythonSettingsWindowService _pythonSettings;

    /// <summary>The user's saved Python nodes (shared with the palette).</summary>
    public SavedPythonNodesViewModel SavedPythonNodes => _savedPythonNodes;

    /// <summary>The selected node if it is a Python node (what "Update from the selected node" takes).</summary>
    public NodeViewModel? SelectedPythonNode => SelectedNode is { IsPython: true } node ? node : null;

    /// <summary>The "Open editor..." button of a Python node's code: the large editor window, modal.</summary>
    private async Task OpenPythonCodeEditorAsync(NodeViewModel node, CodeParameterViewModel code)
    {
        // find: an example with other ports rebuilds the node's ViewModel - the editor follows it by the node's id.
        using var editor = new PythonCodeEditorViewModel(node, code, id => Nodes.FirstOrDefault(n => n.Node.Id == id));
        await _pythonCode.ShowAsync(editor);
    }

    /// <summary>Double-click on a Python node: its code editor.</summary>
    [RelayCommand]
    private Task EditPythonCodeAsync(NodeViewModel? node) =>
        (node ?? SelectedNode) is { IsPython: true } python && python.Parameters.OfType<CodeParameterViewModel>().FirstOrDefault() is { } code
            ? OpenPythonCodeEditorAsync(python, code)
            : Task.CompletedTask;

    /// <summary>The node menu's "Edit code..." (the menu acts on the selected node).</summary>
    [RelayCommand]
    private Task EditContextPythonCodeAsync() => EditPythonCodeAsync(SelectedNode);

    // ---- saved Python nodes ----

    /// <summary>
    /// The node menu's "Save as Python node...": asks for a name and a description, then saves the node - its ports,
    /// code and variable values - so that it can be inserted again from the palette (Scripting > My Python nodes).
    /// </summary>
    [RelayCommand]
    private async Task SaveAsPythonNodeAsync()
    {
        if (SelectedPythonNode is not { Node: PythonNode python } node)
        {
            return;
        }
        // Saved before under its name? Then that one is offered for an update, with its description.
        SavedPythonNode? earlier = _savedPythonNodes.Nodes.FirstOrDefault(
            n => string.Equals(n.Name, python.Title, StringComparison.OrdinalIgnoreCase));
        TemplateDetails? details = await _templateDialogs.AskDetailsAsync("Save as Python node",
            python.Title.Length > 0 ? python.Title : "My Python node", earlier?.Description ?? "",
            _savedPythonNodes.Nodes.Select(n => n.Name).ToList(), allowReplace: true, texts: DetailsTexts.PythonNode);
        if (details is not null)
        {
            SavePythonNode(node, details.Name, details.Description);
        }
    }

    /// <summary>
    /// Saves the Python node <paramref name="node"/> as the saved node <paramref name="name"/> - a new one, or
    /// replacing the one of that name. The node on the canvas takes that name (an undoable rename), so it is clear
    /// which saved node it is. False (and the reason in the status bar) when it could not be saved.
    /// </summary>
    public bool SavePythonNode(NodeViewModel node, string name, string description)
    {
        var python = (PythonNode)node.Node;
        try
        {
            string clean = PythonNodeLibrary.CleanName(name);
            bool replaced = _savedPythonNodes.Library.Exists(clean);
            _savedPythonNodes.Library.Save(SavedPythonNode.From(python, clean, description));
            _savedPythonNodes.Reload();
            if (python.Title != clean)
            {
                RenameNode(node, clean);
            }
            StatusText = $"{(replaced ? "Updated" : "Saved")} the Python node '{clean}' - insert it from the palette: Scripting > My Python nodes.";
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            StatusText = $"Cannot save the Python node: {ex.Message}";
            AppLog.Warning("Save Python node failed", ex);
            return false;
        }
    }

    /// <summary>A saved Python node as a new node in the visible part of the canvas (one undo step).</summary>
    public void InsertSavedPythonNode(SavedPythonNode saved) => AddNodeInView(saved.Name, saved.CreateNode());

    /// <summary>Tools > My Python nodes.</summary>
    [RelayCommand]
    private Task ManagePythonNodesAsync() =>
        _templateDialogs.ShowPythonNodeManagerAsync(new PythonNodeManagerViewModel(this, _templateDialogs, _savedPythonNodes));

    // ---- isolation ----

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
        bool rerun = false;
        foreach (NodeViewModel node in Nodes.Where(n => n.IsPython))
        {
            node.Isolation = _pythonIsolation;
            CheckPythonPackages(node); // another interpreter, or packages just installed: the answer may differ
            if (node.FailedImport is not null)
            {
                // It stopped on a missing module, which may be installed now: compute it again (a new Version tells
                // the cache its old result is stale) - otherwise the error would stay until the next edit.
                node.Node.Invalidate();
                rerun = true;
            }
        }
        if (rerun)
        {
            RequestRefresh();
        }
    }

    // ---- packages the code needs ----

    /// <summary>
    /// Finds the modules the node's code imports that the interpreter lacks - before the code runs, so the node can
    /// say "Not installed: scikit-image" with an Install button instead of failing with "No module named 'skimage'".
    /// Called when the node is created, after its code changed and after Python's setup changed. Cheap after the first
    /// time: the runtime remembers its answers per module (one Python start for a whole project).
    /// </summary>
    /// <remarks>
    /// "async void": started from places that cannot wait (a constructor-like path, a property callback) - so
    /// everything is inside try/catch. The await continues on the UI thread (it started there), where the node's
    /// property may be set.
    /// </remarks>
    private async void CheckPythonPackages(NodeViewModel node)
    {
        if (node.Node is not PythonNode python || PythonNode.Runtime is not { } runtime)
        {
            return;
        }
        string code = python.Code;
        try
        {
            IReadOnlyList<string> missing = await runtime.FindMissingModulesAsync(PythonImports.Modules(code));
            if (python.Code == code) // otherwise a newer check (for the newer code) has the say
            {
                node.MissingModules = missing;
            }
        }
        catch (Exception ex)
        {
            AppLog.Warning("Checking the packages of a Python node failed", ex);
        }
    }
}
