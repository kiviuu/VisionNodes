using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VisionNodes.App.Services;
using VisionNodes.Core.Export.Python;

namespace VisionNodes.App.ViewModels;

/// <summary>One remark about the script, for the list above the code.</summary>
public sealed class PythonNoteViewModel(PythonExportNote note)
{
    public string Message { get; } = note.Message;

    public bool IsMayDiffer { get; } = note.Kind == PythonNoteKind.MayDiffer;

    public bool IsWarning { get; } = note.Kind == PythonNoteKind.Warning;

    public bool IsInfo { get; } = note.Kind == PythonNoteKind.Info;

    /// <summary>"lines 40-52", or "" for a note about the whole script.</summary>
    public string Where { get; } = note.Lines.Count == 0 ? ""
        : "line" + (note.Lines.Count > 1 || note.Lines[0].First != note.Lines[0].Last ? "s " : " ") +
          string.Join(", ", note.Lines.Select(l => l.First == l.Last ? $"{l.First}" : $"{l.First}-{l.Last}"));
}

/// <summary>
/// The "Python export" window: the generated script (read-only, highlighted), its remarks, and Copy / Save. The
/// export itself is Core's (PythonExporter); this class only shows it and hands it on.
/// </summary>
public sealed partial class PythonExportViewModel : ViewModelBase
{
    private readonly Func<PythonExportOptions, PythonExportResult> _export;
    private readonly IClipboardService _clipboard;
    private readonly IFileDialogService _dialogs;
    private readonly string _fileName;

    /// <param name="export">Generates the script; called again when an option changes.</param>
    public PythonExportViewModel(string title, string fileName, Func<PythonExportOptions, PythonExportResult> export,
        IClipboardService clipboard, IFileDialogService dialogs)
    {
        Title = title;
        _fileName = fileName;
        _export = export;
        _clipboard = clipboard;
        _dialogs = dialogs;
        Regenerate();
    }

    public string Title { get; }

    /// <summary>The script. A new value replaces the whole text (the view re-highlights it).</summary>
    [ObservableProperty]
    public partial string Code { get; set; } = "";

    /// <summary>Line ranges (1-based, inclusive) whose result may differ from the app - drawn highlighted.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<(int First, int Last)> MayDifferLines { get; set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<PythonNoteViewModel> Notes { get; set; } = [];

    /// <summary>With the "python script.py folder -o results" part (on by default).</summary>
    [ObservableProperty]
    public partial bool IncludeCommandLine { get; set; } = true;

    [ObservableProperty]
    public partial string StatusText { get; set; } = "";

    /// <summary>The libraries the script needs, as a pip command - in the versions it was tested with.</summary>
    public string PipCommand => "pip install numpy opencv-contrib-python==4.14.0.94";

    public string TestedWith => $"Tested with {PythonExportVersions.TestedWith}.";

    partial void OnIncludeCommandLineChanged(bool value) => Regenerate();

    private void Regenerate()
    {
        try
        {
            PythonExportResult result = _export(new PythonExportOptions { IncludeCommandLine = IncludeCommandLine });
            MayDifferLines = result.MayDifferLines.ToList();
            Notes = result.Notes.Select(n => new PythonNoteViewModel(n)).ToList();
            Code = result.Code;
            int lines = Code.Count(c => c == '\n');
            StatusText = $"{lines} lines." + (Notes.Any(n => n.IsMayDiffer)
                ? " Highlighted lines may give slightly different results than the app."
                : " Every step computes the same pixels as the app (verified for the tested versions).");
        }
        catch (ArgumentException ex)
        {
            // The exported nodes were deleted meanwhile: keep the last script, say why it is not updated.
            StatusText = $"Cannot export again: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task CopyAsync()
    {
        try
        {
            await _clipboard.SetTextAsync(Code);
            StatusText = "Copied the script to the clipboard.";
        }
        catch (Exception ex)
        {
            StatusText = $"Cannot copy: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task CopyPipCommandAsync()
    {
        try
        {
            await _clipboard.SetTextAsync(PipCommand);
            StatusText = "Copied the pip command.";
        }
        catch (Exception ex)
        {
            StatusText = $"Cannot copy: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        string? path = await _dialogs.SavePythonAsync(_fileName);
        if (path is null)
        {
            return;
        }
        try
        {
            // UTF-8 WITHOUT a byte order mark: Python reads it either way, other tools (shells, diff) prefer it so.
            await File.WriteAllTextAsync(path, Code, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            StatusText = $"Saved {Path.GetFileName(path)}.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText = $"Cannot save: {ex.Message}";
            AppLog.Warning("Save Python script failed", ex);
        }
    }
}
