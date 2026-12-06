using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VisionNodes.App.Services;
using VisionNodes.App.ViewModels.Editor;
using VisionNodes.Core.Nodes.Scripting;

namespace VisionNodes.App.ViewModels;

/// <summary>
/// The "My Python nodes" window: the user's saved Python nodes with Insert, Edit (name / description), Update from
/// the selected node and Delete - the same as "My templates" (<see cref="TemplateManagerViewModel"/>).
/// </summary>
/// <remarks>
/// The code of a saved node is changed the way it is written: insert it, edit the node's code in its editor, then
/// "Update from selected node". No second code editor here - the node's own one already runs the code and shows the
/// result, which a list entry could not.
/// The window is modal, so the editor's selection cannot change while it is open.
/// </remarks>
public sealed partial class PythonNodeManagerViewModel : ViewModelBase
{
    private readonly EditorViewModel _editor;
    private readonly ITemplateDialogService _dialogs;
    private readonly SavedPythonNodesViewModel _saved;

    public PythonNodeManagerViewModel(EditorViewModel editor, ITemplateDialogService dialogs, SavedPythonNodesViewModel saved)
    {
        _editor = editor;
        _dialogs = dialogs;
        _saved = saved;
        Refresh(selectName: editor.SelectedPythonNode?.Title);
    }

    public ObservableCollection<SavedPythonNode> Nodes { get; } = new();

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(InsertCommand), nameof(EditCommand), nameof(UpdateFromSelectedCommand), nameof(DeleteCommand))]
    [NotifyPropertyChangedFor(nameof(UpdateHint))]
    public partial SavedPythonNode? Selected { get; set; }

    /// <summary>The result of the last action ("Renamed ...", or what went wrong).</summary>
    [ObservableProperty]
    public partial string Message { get; set; } = "";

    public bool IsEmpty => Nodes.Count == 0;

    /// <summary>Where the files are (the view's "Open folder" button).</summary>
    public string Folder => _saved.Library.Folder;

    /// <summary>The tooltip of "Update from selected node": which node it would take.</summary>
    public string UpdateHint => _editor.SelectedPythonNode is { } node
        ? $"Replace the ports, code and variable values of '{Selected?.Name}' with those of the selected node '{node.Title}' (the name and description stay)."
        : "Select a Python node on the canvas first.";

    private bool HasSelection() => Selected is not null;

    private bool CanUpdate() => Selected is not null && _editor.SelectedPythonNode is not null;

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Insert()
    {
        _editor.InsertSavedPythonNode(Selected!);
        Message = $"Inserted '{Selected!.Name}' into the project.";
    }

    /// <summary>Name and description: a rename keeps the content, a new description is simply saved with it.</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private async Task EditAsync()
    {
        SavedPythonNode node = Selected!;
        TemplateDetails? details = await _dialogs.AskDetailsAsync("Edit Python node", node.Name, node.Description,
            Nodes.Select(n => n.Name).ToList(), allowReplace: false, ownName: node.Name, texts: DetailsTexts.PythonNode);
        if (details is null)
        {
            return;
        }
        Run(() =>
        {
            if (details.Name != node.Name)
            {
                _saved.Library.Rename(node.Name, details.Name);
            }
            if (details.Description != node.Description)
            {
                _saved.Library.Save(node with { Name = details.Name, Description = details.Description });
            }
            // Nodes already on the canvas keep their name: they are copies, not links to the saved node.
            return details.Name == node.Name ? $"Updated '{node.Name}'." : $"Renamed '{node.Name}' to '{details.Name}'.";
        }, selectName: details.Name);
    }

    /// <summary>Overwrites the saved node with the selected Python node; the name and description stay.</summary>
    [RelayCommand(CanExecute = nameof(CanUpdate))]
    private async Task UpdateFromSelectedAsync()
    {
        SavedPythonNode node = Selected!;
        NodeViewModel source = _editor.SelectedPythonNode!;
        if (!await _dialogs.ConfirmAsync("Update Python node",
                $"Replace the ports, code and variable values of '{node.Name}' with those of the selected node '{source.Title}'?\nThe old code cannot be restored.",
                "Update"))
        {
            return;
        }
        Run(() => _editor.SavePythonNode(source, node.Name, node.Description)
            ? $"'{node.Name}' now has the code of the selected node."
            : _editor.StatusText, selectName: node.Name);
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private async Task DeleteAsync()
    {
        SavedPythonNode node = Selected!;
        if (!await _dialogs.ConfirmAsync("Delete Python node",
                $"Delete the saved Python node '{node.Name}'?\nIts file is removed; nodes already in projects are not affected.",
                "Delete"))
        {
            return;
        }
        Run(() =>
        {
            _saved.Library.Delete(node.Name);
            return $"Deleted '{node.Name}'.";
        }, selectName: null);
    }

    // ---- packs (*.vnnodes) ----

    /// <summary>File dialogs over this window - set by the window when it opens (it owns them).</summary>
    public IFileDialogService? Files { get; set; }

    /// <summary>Shows the import window over this window; true = import. Set by the window when it opens.</summary>
    public Func<PythonNodeImportViewModel, Task<bool>>? ShowImport { get; set; }

    /// <summary>Saves the given saved nodes (the list's selection) into one pack file.</summary>
    public async Task ExportAsync(IReadOnlyList<SavedPythonNode> nodes)
    {
        if (nodes.Count == 0 || Files is null)
        {
            Message = "Select the nodes to export first (Ctrl+click or Shift+click selects several).";
            return;
        }
        string suggested = nodes.Count == 1 ? SafeFileName(nodes[0].Name) : "python-nodes";
        if (await Files.SavePythonNodePackAsync(suggested + PythonNodePack.Extension) is not { } path)
        {
            return;
        }
        try
        {
            PythonNodePack.Write(path, nodes);
            Message = $"Exported {Count(nodes.Count)} to {Path.GetFileName(path)}.";
            AppLog.Info($"Python nodes exported: {nodes.Count} to {path}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Message = $"Export failed: {ex.Message}";
            AppLog.Warning("Python node export failed", ex);
        }
    }

    /// <summary>
    /// Reads a pack, shows what it holds (code, approval, name conflicts) and saves the nodes the user keeps.
    /// Approves nothing: see <see cref="PythonNodeImportViewModel"/>.
    /// </summary>
    [RelayCommand]
    private async Task ImportAsync()
    {
        if (Files is null || ShowImport is null || await Files.OpenPythonNodePackAsync() is not { } path)
        {
            return;
        }
        PythonNodePackContent content;
        try
        {
            content = PythonNodePack.Read(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Message = $"Cannot import {Path.GetFileName(path)}: {ex.Message}";
            return;
        }

        var import = new PythonNodeImportViewModel(Path.GetFileName(path), content, _saved.Library.LoadAll(),
            code => PythonNode.IsApproved(code, PythonNode.Runtime));
        if (!await ShowImport(import))
        {
            return;
        }
        IReadOnlyList<(SavedPythonNode Node, ImportChoice Choice)> chosen = import.Selection;
        string? last = null;
        Run(() =>
        {
            int imported = 0;
            foreach ((SavedPythonNode node, ImportChoice choice) in chosen)
            {
                if (_saved.Library.Import(node, choice) is { } name)
                {
                    imported++;
                    last = name;
                }
            }
            AppLog.Info($"Python nodes imported: {imported} from {path}");
            return $"Imported {Count(imported)}. Code that is not approved here runs after you review it in the node.";
        }, selectName: null);
        Selected = Nodes.FirstOrDefault(n => string.Equals(n.Name, last, StringComparison.OrdinalIgnoreCase)) ?? Selected;
    }

    private static string Count(int nodes) => nodes == 1 ? "1 Python node" : $"{nodes} Python nodes";

    /// <summary>A node's name as a file name (characters not allowed in file names replaced).</summary>
    private static string SafeFileName(string name)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        string safe = new string(name.Select(c => invalid.Contains(c) || c is '/' or '\\' or ':' ? '_' : c).ToArray()).Trim();
        return safe.Length == 0 ? "python-nodes" : safe;
    }

    /// <summary>Runs one change, reports the result (or the error) and reloads the list and the palette.</summary>
    private void Run(Func<string> change, string? selectName)
    {
        try
        {
            Message = change();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            Message = $"Failed: {ex.Message}";
            AppLog.Warning("Python node library operation failed", ex);
        }
        Refresh(selectName);
    }

    /// <summary>Reads the folder again (also updating the palette) and selects one node by name.</summary>
    private void Refresh(string? selectName)
    {
        _saved.Reload();
        Nodes.Clear();
        foreach (SavedPythonNode node in _saved.Nodes)
        {
            Nodes.Add(node);
        }
        Selected = Nodes.FirstOrDefault(n => string.Equals(n.Name, selectName, StringComparison.OrdinalIgnoreCase))
                   ?? Nodes.FirstOrDefault();
        OnPropertyChanged(nameof(IsEmpty));
    }
}
