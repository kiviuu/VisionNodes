using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VisionNodes.App.Services;
using VisionNodes.App.ViewModels.Editor;
using VisionNodes.Core.Batch;
using VisionNodes.Core.Nodes.IO;
using VisionNodes.Core.Registry;
using VisionNodes.Core.Serialization;
using VisionNodes.Core.Settings;
using VisionNodes.Core.Templates;

namespace VisionNodes.App.ViewModels;

/// <summary>
/// The main window: palette, menu and the project file (new / open / save) around the node editor.
/// All graph logic lives in <see cref="EditorViewModel"/>.
/// </summary>
public partial class MainViewModel : ViewModelBase
{
    private readonly IFileDialogService _fileDialogs;
    private readonly IMessageDialogService _messages;
    private readonly IBatchWindowService _batchWindow;
    private readonly ISweepWindowService _sweepWindow;
    private readonly NodeRegistry _registry;
    private readonly IHelpService _help;
    private readonly IPythonSettingsWindowService _pythonSettings;
    private readonly ISettingsWindowService _settingsWindow;
    private readonly AppLimitsStore _limits;
    private readonly IRecentProjectsStore _recentStore;
    private readonly List<string> _recentPaths;

    private const int MaxRecentProjects = 10;

    public MainViewModel(NodeRegistry registry, IFileDialogService fileDialogs, IMessageDialogService messages,
        IBatchWindowService batchWindow, IHelpService help, IRecentProjectsStore recentStore, IClipboardService clipboard,
        UserTemplateStore userTemplates, ITemplateDialogService templateDialogs, ICompareWindowService compareWindows,
        IPythonExportWindowService pythonExport, IPythonSettingsWindowService pythonSettings, IPythonCodeWindowService pythonCode,
        IDatasetReviewWindowService datasetReview, SavedPythonNodesViewModel savedPythonNodes, ISweepWindowService sweepWindow,
        ITrainingWindowService training, ThemeService themes, AppLimitsStore limits, ISettingsWindowService settingsWindow)
    {
        _limits = limits;
        _settingsWindow = settingsWindow;
        Theme = new ThemeMenuViewModel(themes);
        _sweepWindow = sweepWindow;
        _registry = registry;
        _pythonSettings = pythonSettings;
        _fileDialogs = fileDialogs;
        _messages = messages;
        _batchWindow = batchWindow;
        _help = help;
        _recentStore = recentStore;
        _recentPaths = recentStore.Load().ToList();
        RebuildRecentMenu();

        Palette = BuildPalette(registry, savedPythonNodes);
        Editor = new EditorViewModel(registry, fileDialogs, clipboard, userTemplates, templateDialogs, compareWindows, pythonExport, pythonCode,
            savedPythonNodes, pythonSettings, datasetReview, training);

        // The title shows "*" for unsaved changes: re-read it whenever the editor's IsDirty changes.
        Editor.PropertyChanged += OnEditorPropertyChanged;

        // Tools > Settings: the editor's number of nodes at once, now and after every Save (raised on the UI thread).
        Editor.UseNodesAtOnce(limits.Current[AppLimits.EditorNodesAtOnce]);
        limits.Changed += (_, _) => Editor.UseNodesAtOnce(limits.Current[AppLimits.EditorNodesAtOnce]);
    }

    public EditorViewModel Editor { get; }

    /// <summary>View > Theme.</summary>
    public ThemeMenuViewModel Theme { get; }

    /// <summary>
    /// Top level of the palette tree: the sources (Load image, Image folder, Video) on their own, then one
    /// collapsible group per category.
    /// Mixed element types (item / category) - the view picks a template for each by its type.
    /// </summary>
    public IReadOnlyList<object> Palette { get; }

    /// <summary>Selected palette entry: a node type, or a category (which cannot be added).</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddNodeCommand))]
    public partial object? SelectedPaletteItem { get; set; }

    private static IReadOnlyList<object> BuildPalette(NodeRegistry registry, SavedPythonNodesViewModel savedPythonNodes)
    {
        // Output is not in the palette: there is exactly one, created by the editor and never deleted.
        // The other Input/Output nodes are the sources every pipeline starts with, so they sit on top,
        // without a group: Load image first (the usual start), then the rest by name (registry order).
        List<NodeDescriptor> visible = registry.Nodes
            .Where(d => d.NodeType != typeof(OutputNode) && !d.IsHidden)
            .ToList();
        var palette = new List<object>();
        palette.AddRange(visible
            .Where(IsSource)
            .OrderBy(d => d.NodeType != typeof(LoadImageNode)) // false < true: Load image first; OrderBy is stable
            .Select(d => new PaletteItemViewModel(d)));
        palette.AddRange(visible
            .Where(d => !IsSource(d))
            .GroupBy(d => d.Category)
            .Select(g => new PaletteCategoryViewModel(g.Key, Entries(g.Key, g))));
        return palette;

        // A category's node types; Scripting also gets the user's saved Python nodes - a nested, expandable list,
        // the same object for the whole session (it refreshes its own items after a save or a delete).
        List<object> Entries(string category, IEnumerable<NodeDescriptor> descriptors)
        {
            List<object> entries = descriptors.Select(d => (object)new PaletteItemViewModel(d)).ToList();
            if (category == savedPythonNodes.ParentCategory)
            {
                entries.Add(savedPythonNodes.PaletteCategory);
            }
            return entries;
        }

        static bool IsSource(NodeDescriptor d) => d.Category == "Input/Output";
    }

    /// <summary>Full path of the open project file; null for a document that was never saved.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DocumentName), nameof(WindowTitle))]
    public partial string? ProjectPath { get; set; }

    public string DocumentName => ProjectPath is null ? "Untitled" : Path.GetFileNameWithoutExtension(ProjectPath);

    /// <summary>"*Pipeline - VisionNodes" - the usual way desktop apps show unsaved changes.</summary>
    public string WindowTitle => $"{(Editor.IsDirty ? "*" : "")}{DocumentName} - VisionNodes";

    private void OnEditorPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(EditorViewModel.IsDirty))
        {
            OnPropertyChanged(nameof(WindowTitle));
        }
    }

    // ---- nodes ----

    [RelayCommand(CanExecute = nameof(CanAddNode))]
    private void AddNode() => Editor.AddNode((PaletteItemViewModel)SelectedPaletteItem!);

    private bool CanAddNode() => SelectedPaletteItem is PaletteItemViewModel;

    [RelayCommand]
    private async Task OpenImageAsync()
    {
        string? path = await _fileDialogs.OpenImageAsync();
        if (path is not null)
        {
            Editor.OpenImage(path);
        }
    }

    // ---- batch ----

    /// <summary>
    /// Plans the run from a snapshot of the current graph and opens the batch window - also when the
    /// plan fails: the window then explains what is missing (no Image folder, no output folder...).
    /// </summary>
    [RelayCommand]
    private Task RunBatchAsync()
    {
        BatchPlan? plan = BatchPlan.TryCreate(Editor.CreateSnapshot(), out string? problem);
        return _batchWindow.ShowAsync(new BatchViewModel(plan, problem) { Parallelism = _limits.Current[AppLimits.BatchParallelism] });
    }

    /// <summary>
    /// Batch > Parameter sweep: a snapshot of the graph now, the window to choose what to vary - and Apply writes the
    /// chosen setting back into the editor as one undo step.
    /// </summary>
    [RelayCommand]
    private Task RunSweepAsync() =>
        _sweepWindow.ShowAsync(new SweepViewModel(Editor.CreateSnapshot(), _registry, _fileDialogs, Editor.ApplySweepSetting,
            _limits.Current[AppLimits.SweepCombinations]) { Parallelism = _limits.Current[AppLimits.BatchParallelism] });

    // ---- help ----

    /// <summary>
    /// F1 / "?": the page of the node selected on the canvas; if none, of the node selected in the palette
    /// (read about a node before adding it); otherwise "Getting started".
    /// </summary>
    [RelayCommand]
    private void ShowHelp() =>
        _help.Show(Editor.SelectedNode?.Descriptor ?? (SelectedPaletteItem as PaletteItemViewModel)?.Descriptor);

    [RelayCommand]
    private void ShowGettingStarted() => _help.Show(null);

    /// <summary>Tools > Python nodes: the notice about the risks, the interpreter, the sandbox, the approved code.</summary>
    [RelayCommand]
    private void ShowPythonSettings() => _pythonSettings.Show();

    /// <summary>Tools > Settings: the limits of the app (memory, time, how much runs at once).</summary>
    [RelayCommand]
    private Task ShowSettingsAsync() => _settingsWindow.ShowAsync();

    // ---- project file ----

    [RelayCommand]
    private async Task NewProjectAsync()
    {
        if (!await ConfirmDiscardChangesAsync())
        {
            return;
        }
        Editor.NewDocument();
        ProjectPath = null;
        Editor.StatusText = "New project.";
    }

    [RelayCommand]
    private async Task OpenProjectAsync()
    {
        if (!await ConfirmDiscardChangesAsync())
        {
            return;
        }
        string? path = await _fileDialogs.OpenProjectAsync();
        if (path is not null)
        {
            await OpenProjectFileAsync(path);
        }
    }

    /// <summary>File > Open recent > one of the entries (CommandParameter = the path).</summary>
    [RelayCommand]
    private async Task OpenRecentAsync(string path)
    {
        if (!await ConfirmDiscardChangesAsync())
        {
            return;
        }
        if (!File.Exists(path))
        {
            // Moved or deleted since: say so and drop it from the list.
            Editor.StatusText = $"{Path.GetFileName(path)} no longer exists ({path}).";
            ForgetRecent(path);
            return;
        }
        await OpenProjectFileAsync(path);
    }

    /// <summary>
    /// The project given on the command line (also what a double-click on a .vnproj passes, once the installer
    /// registers the file type). Called after the recovery question: recovered, unsaved work is not replaced without
    /// the usual "Save changes?".
    /// </summary>
    public async Task OpenFromCommandLineAsync(string path)
    {
        path = Path.GetFullPath(path); // relative to the folder the app was started in
        if (!File.Exists(path))
        {
            Editor.StatusText = $"{Path.GetFileName(path)} does not exist ({path}).";
            return;
        }
        if (await ConfirmDiscardChangesAsync())
        {
            await OpenProjectFileAsync(path);
        }
    }

    [RelayCommand]
    private void ClearRecent()
    {
        _recentPaths.Clear();
        _recentStore.Save(_recentPaths);
        RebuildRecentMenu();
    }

    private async Task OpenProjectFileAsync(string path)
    {
        try
        {
            GraphDocument document = await GraphDocumentFile.LoadAsync(path);
            (document, string? leftOut) = await WithAllowedNetworkPathsAsync(document, Path.GetFileName(path), Path.GetDirectoryName(path)!, path);
            List<string> warnings = [.. Editor.LoadDocument(document, Path.GetDirectoryName(path)!)];
            if (leftOut is not null)
            {
                warnings.Insert(0, leftOut);
            }
            ProjectPath = path;
            RememberRecent(path);
            Editor.StatusText = warnings.Count == 0
                ? $"Opened {Path.GetFileName(path)}."
                : $"Opened {Path.GetFileName(path)} with {warnings.Count} warning(s): {string.Join(" ", warnings)}";
        }
        // The exceptions Core documents for broken or unreadable files - not "catch everything":
        // a real bug should still surface instead of being shown as "cannot open".
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or IOException
                                       or UnauthorizedAccessException)
        {
            Editor.StatusText = $"Cannot open {Path.GetFileName(path)}: {ex.Message}";
            AppLog.Warning($"Open project {path} failed", ex);
        }
    }

    /// <summary>
    /// The document as it may be loaded: unchanged, or - when it reads files from other computers and the user does not
    /// allow that - with those paths emptied, plus a line saying so. Asked BEFORE loading: loading starts the
    /// computation, which opens the files.
    /// </summary>
    /// <param name="projectFile">The project's own file: its server does not count (see NetworkPaths).</param>
    private async Task<(GraphDocument Document, string? LeftOut)> WithAllowedNetworkPathsAsync(GraphDocument document, string projectName,
        string? projectDirectory, string? projectFile)
    {
        IReadOnlyList<NetworkPathUse> uses = NetworkPaths.Find(document, _registry, projectDirectory, projectFile);
        if (uses.Count == 0)
        {
            return (document, null);
        }
        if (await _messages.AskAllowNetworkPathsAsync(projectName, uses))
        {
            AppLog.Info($"Network paths allowed for {projectName}: {uses.Count}");
            return (document, null);
        }
        AppLog.Info($"Network paths left out of {projectName}: {uses.Count}");
        return (NetworkPaths.Without(document, uses),
            $"{uses.Count} file{(uses.Count == 1 ? "" : "s")} on other computers left out (choose local ones).");
    }

    // ---- recovery after an unexpected end ----

    /// <summary>
    /// At the start: offers the backups that runs of the app which did not end normally left behind, newest first.
    /// At most one is recovered (there is one editor); after that, or after "Later", the rest stay for the next start.
    /// </summary>
    /// <remarks>Takes over the backups: each is deleted (recovered / discarded) or released (kept for later).</remarks>
    public async Task OfferRecoveryAsync(IReadOnlyList<AutosaveBackup> backups)
    {
        int next = 0;
        try
        {
            while (next < backups.Count)
            {
                AutosaveBackup backup = backups[next++];
                RecoveryChoice choice = await _messages.AskRecoverAsync(backup.OriginalPath, backup.SavedAt);
                if (choice == RecoveryChoice.Discard)
                {
                    backup.Delete();
                    continue; // an older one may still be worth having
                }
                if (choice == RecoveryChoice.Recover)
                {
                    await RecoverAsync(backup);
                }
                else
                {
                    backup.Dispose(); // Later
                }
                return;
            }
        }
        finally
        {
            // Whatever was not asked about (one was recovered, "Later", or an exception): offered again next time.
            for (int i = next; i < backups.Count; i++)
            {
                backups[i].Dispose();
            }
        }
    }

    private async Task RecoverAsync(AutosaveBackup backup)
    {
        try
        {
            // Absolute paths (no project folder) and NOT marked as saved: the recovered state exists only in the
            // backup, so the title gets its "*" and closing asks "Save changes?" - until the user saves it.
            GraphDocument document = await backup.LoadAsync();
            // The backup may be of a project that came from somebody else: the same question as when opening it.
            (document, string? leftOut) = await WithAllowedNetworkPathsAsync(document, "The recovered project", projectDirectory: null,
                backup.OriginalPath);
            List<string> warnings = [.. Editor.LoadDocument(document, projectDirectory: null, markSaved: false)];
            if (leftOut is not null)
            {
                warnings.Insert(0, leftOut);
            }
            ProjectPath = backup.OriginalPath; // Save writes to the original project file (Untitled: asks where)
            backup.Delete(); // it is in the editor now; this session makes its own backups from here on
            Editor.StatusText = "Recovered the unsaved changes - save the project to keep them."
                                + (warnings.Count == 0 ? "" : $" {warnings.Count} warning(s): {string.Join(" ", warnings)}");
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or IOException
                                       or UnauthorizedAccessException)
        {
            // Damaged: it never will open, so do not offer it again. Written by a newer version (NotSupported) or
            // unreadable right now (IO): keep it, a later start may succeed.
            if (ex is InvalidDataException)
            {
                backup.Delete();
            }
            else
            {
                backup.Dispose();
            }
            Editor.StatusText = $"Cannot recover the unsaved changes: {ex.Message}";
            AppLog.Warning("Recovering an autosave backup failed", ex);
        }
    }

    // ---- recent projects ----

    /// <summary>File > Open recent: one menu entry per remembered project, newest first.</summary>
    public ObservableCollection<MenuItemViewModel> RecentProjects { get; } = new();

    public bool HasRecentProjects => _recentPaths.Count > 0;

    /// <summary>Moves (or adds) <paramref name="path"/> to the top of the list and saves it.</summary>
    private void RememberRecent(string path)
    {
        _recentPaths.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        _recentPaths.Insert(0, path);
        if (_recentPaths.Count > MaxRecentProjects)
        {
            _recentPaths.RemoveRange(MaxRecentProjects, _recentPaths.Count - MaxRecentProjects);
        }
        _recentStore.Save(_recentPaths);
        RebuildRecentMenu();
    }

    private void ForgetRecent(string path)
    {
        _recentPaths.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        _recentStore.Save(_recentPaths);
        RebuildRecentMenu();
    }

    private void RebuildRecentMenu()
    {
        RecentProjects.Clear();
        for (int i = 0; i < _recentPaths.Count; i++)
        {
            string path = _recentPaths[i];
            // "_1" = access key 1. A "_" inside a file name must be doubled ("__"), otherwise the menu would
            // eat it and underline the next letter as an access key.
            string name = Path.GetFileName(path).Replace("_", "__");
            string folder = (Path.GetDirectoryName(path) ?? "").Replace("_", "__");
            RecentProjects.Add(new MenuItemViewModel($"_{i + 1}  {name}   ({folder})", command: OpenRecentCommand,
                commandParameter: path));
        }
        if (_recentPaths.Count > 0)
        {
            RecentProjects.Add(new MenuItemViewModel("_Clear the list", command: ClearRecentCommand));
        }
        OnPropertyChanged(nameof(HasRecentProjects));
    }

    [RelayCommand]
    private Task SaveAsync() => SaveCoreAsync(saveAs: false);

    [RelayCommand]
    private Task SaveAsAsync() => SaveCoreAsync(saveAs: true);

    /// <returns>True when the project was saved (false: cancelled or failed).</returns>
    private async Task<bool> SaveCoreAsync(bool saveAs)
    {
        string? path = ProjectPath;
        if (saveAs || path is null)
        {
            path = await _fileDialogs.SaveProjectAsync($"{DocumentName}.{FileDialogService.ProjectExtension}");
            if (path is null)
            {
                return false;
            }
        }

        try
        {
            // Paths of images are stored relative to the project folder, so the folder can be moved.
            GraphDocument document = Editor.CaptureDocument(Path.GetDirectoryName(path)!);
            await GraphDocumentFile.SaveAsync(path, document); // atomic: temp file + rename
            Editor.MarkSaved();
            ProjectPath = path;
            RememberRecent(path);
            Editor.StatusText = $"Saved {Path.GetFileName(path)}.";
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Editor.StatusText = $"Cannot save {Path.GetFileName(path)}: {ex.Message}";
            AppLog.Warning($"Save project {path} failed", ex);
            return false;
        }
    }

    /// <summary>
    /// "Save changes before continuing?" Returns true when it is OK to throw the current document away
    /// (nothing unsaved, saved now, or the user chose "Don't save").
    /// </summary>
    public async Task<bool> ConfirmDiscardChangesAsync()
    {
        if (!Editor.IsDirty)
        {
            return true;
        }
        return await _messages.AskSaveChangesAsync(DocumentName) switch
        {
            UnsavedChangesChoice.Save => await SaveCoreAsync(saveAs: false),
            UnsavedChangesChoice.DontSave => true,
            _ => false
        };
    }
}
