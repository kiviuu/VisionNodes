using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VisionNodes.App.Services;
using VisionNodes.App.ViewModels.Editor;
using VisionNodes.Core.Templates;

namespace VisionNodes.App.ViewModels;

/// <summary>
/// The "My templates" window: the user's own templates with Insert, Edit (name / description), Replace with
/// the selection and Delete. Built-in templates are not listed: they are part of the program and read-only.
/// </summary>
/// <remarks>
/// The window is modal, so the editor's selection cannot change while it is open - "Replace with selection"
/// always means the nodes that were selected when the window was opened.
/// </remarks>
public sealed partial class TemplateManagerViewModel : ViewModelBase
{
    private readonly EditorViewModel _editor;
    private readonly ITemplateDialogService _dialogs;
    private readonly UserTemplateStore _store;

    public TemplateManagerViewModel(EditorViewModel editor, ITemplateDialogService dialogs, UserTemplateStore store)
    {
        _editor = editor;
        _dialogs = dialogs;
        _store = store;
        Refresh(selectName: null);
    }

    public ObservableCollection<PipelineTemplate> Templates { get; } = new();

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(InsertCommand), nameof(EditCommand), nameof(ReplaceWithSelectionCommand), nameof(DeleteCommand))]
    public partial PipelineTemplate? Selected { get; set; }

    /// <summary>The result of the last action ("Renamed ...", or what went wrong).</summary>
    [ObservableProperty]
    public partial string Message { get; set; } = "";

    public bool IsEmpty => Templates.Count == 0;

    /// <summary>Where the template files are (the view's "Open folder" button).</summary>
    public string Folder => _store.Folder;

    /// <summary>How many nodes "Replace with selection" would take, for the button's tooltip.</summary>
    public string ReplaceHint => _editor.TemplateSelectionCount is var count and > 0
        ? $"Replace the selected template's nodes with the {count} node(s) selected on the canvas (name and description stay)."
        : "Select nodes on the canvas first.";

    private bool HasSelection() => Selected is not null;

    private bool CanReplace() => Selected is not null && _editor.TemplateSelectionCount > 0;

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Insert()
    {
        _editor.InsertTemplateCommand.Execute(Selected);
        Message = $"Inserted '{Selected!.Name}' into the project.";
    }

    /// <summary>Name and description: a rename keeps the content, a new description is simply saved with it.</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private async Task EditAsync()
    {
        PipelineTemplate template = Selected!;
        TemplateDetails? details = await _dialogs.AskDetailsAsync("Edit template", template.Name, template.Description,
            Templates.Select(t => t.Name).ToList(), allowReplace: false, ownName: template.Name);
        if (details is null)
        {
            return;
        }
        Run(() =>
        {
            if (details.Name != template.Name)
            {
                _store.Rename(template.Name, details.Name);
            }
            if (details.Description != template.Description)
            {
                _store.Save(template with { Name = details.Name, Description = details.Description });
            }
            return details.Name == template.Name ? $"Updated '{template.Name}'." : $"Renamed '{template.Name}' to '{details.Name}'.";
        }, selectName: details.Name);
    }

    /// <summary>Overwrites the template's nodes with the ones selected on the canvas; name and description stay.</summary>
    [RelayCommand(CanExecute = nameof(CanReplace))]
    private async Task ReplaceWithSelectionAsync()
    {
        PipelineTemplate template = Selected!;
        int count = _editor.TemplateSelectionCount;
        if (!await _dialogs.ConfirmAsync("Replace template",
                $"Replace the {template.NodeCount} node(s) of '{template.Name}' with the {count} node(s) selected on the canvas?\nThe old content cannot be restored.",
                "Replace"))
        {
            return;
        }
        Run(() => _editor.SaveTemplateFromSelection(template.Name, template.Description)
            ? $"'{template.Name}' now holds the {count} selected node(s)."
            : _editor.StatusText, selectName: template.Name);
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private async Task DeleteAsync()
    {
        PipelineTemplate template = Selected!;
        if (!await _dialogs.ConfirmAsync("Delete template",
                $"Delete the template '{template.Name}'?\nIts file is removed; projects that already contain it are not affected.",
                "Delete"))
        {
            return;
        }
        Run(() =>
        {
            _store.Delete(template.Name);
            return $"Deleted '{template.Name}'.";
        }, selectName: null);
    }

    /// <summary>Runs one change, reports the result (or the error) and reloads the list and the menus.</summary>
    private void Run(Func<string> change, string? selectName)
    {
        try
        {
            Message = change();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            Message = $"Failed: {ex.Message}";
            AppLog.Warning("Template operation failed", ex);
        }
        Refresh(selectName);
    }

    /// <summary>Reads the templates again (also updating the editor's menus) and selects one by name.</summary>
    private void Refresh(string? selectName)
    {
        _editor.ReloadTemplates();
        Templates.Clear();
        foreach (PipelineTemplate template in _editor.OwnTemplates)
        {
            Templates.Add(template);
        }
        Selected = Templates.FirstOrDefault(t => string.Equals(t.Name, selectName, StringComparison.OrdinalIgnoreCase))
                   ?? Templates.FirstOrDefault();
        OnPropertyChanged(nameof(IsEmpty));
    }
}
