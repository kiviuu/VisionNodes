using System;
using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.Input;
using VisionNodes.App.Services;
using VisionNodes.Core.Export.Python;
using VisionNodes.Core.Groups;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.Scripting;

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
        // The script runs a Python node's code directly - no worker, no sandbox, no approval. Code this app would not
        // run (it came with a project, a template or a pack and nobody approved it) must not leave through the export
        // either: whoever runs the script would run it unreviewed, with all their rights.
        if (UnapprovedPythonNodes(level, selected) is > 0 and var unapproved)
        {
            StatusText = UnapprovedExportMessage(unapproved);
            return;
        }
        string what = selected.Count > 0
            ? $"{selected.Count} selected node{(selected.Count == 1 ? "" : "s")}"
            : CurrentGroup is { } group ? $"the group '{group.Name}'" : "the whole graph";
        string fileName = (CurrentGroup is { } open ? PythonFileName(open.Name) : "pipeline") + ".py";

        _pythonExport.Show(new PythonExportViewModel($"Python export - {what}", fileName,
            options =>
            {
                // Again on every regeneration: a node with foreign code may have been pasted in meanwhile. The window
                // keeps its last script and shows this message (it reports an ArgumentException as "cannot export again").
                if (UnapprovedPythonNodes(level, selected) is > 0 and var count)
                {
                    throw new ArgumentException(UnapprovedExportMessage(count));
                }
                return PythonExporter.Export(root, level, selected, _registry, options);
            }, _systemClipboard, _dialogs));
        StatusText = $"Exported {what} to Python.";
    }

    /// <summary>
    /// The exported Python nodes (the selected ones, or all on the level; inside groups too) whose code is not approved.
    /// Bypassed nodes do not count: the script only passes their input on, their code is not in it.
    /// </summary>
    private static int UnapprovedPythonNodes(Graph level, IReadOnlyCollection<Guid> selected)
    {
        IEnumerable<Node> exported = selected.Count > 0 ? level.Nodes.Where(n => selected.Contains(n.Id)) : level.Nodes;
        return Flatten(exported).OfType<PythonNode>()
            .Count(n => !n.IsBypassed && !PythonNode.IsApproved(n.Code, PythonNode.Runtime));

        static IEnumerable<Node> Flatten(IEnumerable<Node> nodes) =>
            nodes.SelectMany(n => n is GroupNode group ? Flatten(group.Inner.Nodes).Prepend(n) : [n]);
    }

    private static string UnapprovedExportMessage(int count) =>
        $"Not exported: {count} Python node{(count == 1 ? " has" : "s have")} code that is not approved - the script would " +
        "run it without the app's isolation. Select the node, read the code and approve it (or bypass the node), then export again.";

    // "Clean mask" -> "clean_mask": a file name that is also a valid Python module name (for "import clean_mask").
    private static string PythonFileName(string name)
    {
        string clean = new string(name.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) && c < 128 ? c : '_').ToArray()).Trim('_');
        return clean.Length == 0 || char.IsDigit(clean[0]) ? "pipeline" : clean;
    }
}
