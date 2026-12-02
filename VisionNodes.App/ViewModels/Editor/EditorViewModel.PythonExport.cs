using System;
using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.Input;
using VisionNodes.App.Services;
using VisionNodes.Core.Export.Python;
using VisionNodes.Core.Groups;
using VisionNodes.Core.Model;

namespace VisionNodes.App.ViewModels.Editor;

// Export to Python: the selected nodes (or everything shown) as a script, in a window to copy or save it from.
public partial class EditorViewModel
{
    private readonly IPythonExportWindowService _pythonExport;

    /// <summary>
    /// The selected nodes - or, with none selected, everything on the level shown (the main graph or the open
    /// group) - as a Python script in its own window. The window can regenerate it (an option changed), so it gets
    /// the export as a function; it reads the graph as it is at that moment.
    /// </summary>
    [RelayCommand]
    private void ExportPython()
    {
        List<Guid> selected = SelectedNodes.Where(n => !n.IsConnectionPoint).Select(n => n.Node.Id).ToList();
        if (selected.Count == 0 && !_graph.Nodes.Any(n => n is not (GroupInputNode or GroupOutputNode)))
        {
            StatusText = "Nothing to export: the graph is empty.";
            return;
        }
        Graph root = _rootGraph, level = _graph;
        string what = selected.Count > 0
            ? $"{selected.Count} selected node{(selected.Count == 1 ? "" : "s")}"
            : CurrentGroup is { } group ? $"the group '{group.Name}'" : "the whole graph";
        string fileName = (CurrentGroup is { } open ? PythonFileName(open.Name) : "pipeline") + ".py";

        _pythonExport.Show(new PythonExportViewModel($"Python export - {what}", fileName,
            options => PythonExporter.Export(root, level, selected, _registry, options), _systemClipboard, _dialogs));
        StatusText = $"Exported {what} to Python.";
    }

    // "Clean mask" -> "clean_mask": a file name that is also a valid Python module name (for "import clean_mask").
    private static string PythonFileName(string name)
    {
        string clean = new string(name.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) && c < 128 ? c : '_').ToArray()).Trim('_');
        return clean.Length == 0 || char.IsDigit(clean[0]) ? "pipeline" : clean;
    }
}
