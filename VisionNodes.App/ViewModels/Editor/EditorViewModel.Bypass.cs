using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.Input;

namespace VisionNodes.App.ViewModels.Editor;

// Bypass ("mute"): a switched-off node passes its input on unchanged (M on the canvas, the node menu, Edit menu).
public partial class EditorViewModel
{
    /// <summary>The nodes bypass acts on: the selected ones, without the Output node (it has nothing to pass).</summary>
    private List<NodeViewModel> BypassableSelection() => SelectedNodes.Where(n => !n.IsProtected && !n.IsReroute).ToList();

    /// <summary>
    /// The node menu's "Bypass" check mark: on when every selected node is bypassed. Asked when the menu opens
    /// (PrepareContextMenu), so a plain property is enough.
    /// </summary>
    public bool ContextBypassed => BypassableSelection() is { Count: > 0 } nodes && nodes.All(n => n.IsBypassed);

    /// <summary>The node menu shows "Bypass" - not on the Output node.</summary>
    public bool HasContextBypass => BypassableSelection().Count > 0;

    /// <summary>
    /// Switches the bypass of the selected nodes, all in ONE undo step: if all of them are bypassed it is turned
    /// off, otherwise turned on for all (like a "mute" toggle with a mixed selection in an audio editor).
    /// </summary>
    /// <remarks>
    /// The graph may refuse a node (Graph.TrySetBypassed): its passed-on data would not fit a wire further down,
    /// e.g. a bypassed Grayscale would send colour into Otsu. That node then stays as it was, the others still
    /// switch, and the status bar says why.
    /// </remarks>
    [RelayCommand(CanExecute = nameof(CanToggleBypass))]
    private void ToggleBypass()
    {
        List<NodeViewModel> nodes = BypassableSelection();
        if (nodes.Count == 0)
        {
            return;
        }
        bool bypass = !nodes.All(n => n.IsBypassed);
        var problems = new List<string>();
        int switched = 0;

        Edit(bypass ? "Bypass" : "Turn bypass off", () =>
        {
            foreach (NodeViewModel node in nodes)
            {
                if (node.IsBypassed == bypass)
                {
                    continue;
                }
                if (_graph.TrySetBypassed(node.Node.Id, bypass, out string? problem))
                {
                    node.IsBypassed = bypass;
                    switched++;
                }
                else
                {
                    problems.Add(problem!);
                }
            }
            // Output types may have changed (a bypassed Grayscale gives colour): wire colours and tooltips follow.
            RefreshConnectors();
            RequestRefresh();
        });

        string done = switched == 0 ? ""
            : bypass ? $"Bypassed {Count(switched)}: they pass their input on unchanged (M switches back). "
            : $"Bypass turned off for {Count(switched)}. ";
        StatusText = problems.Count switch
        {
            0 => done.TrimEnd(),
            1 => done + problems[0],
            _ => done + problems[0] + $" (and {problems.Count - 1} more node(s) for the same reason)"
        };

        static string Count(int n) => n == 1 ? "1 node" : $"{n} nodes";
    }

    private bool CanToggleBypass() => SelectedNodes.Any(n => !n.IsProtected && !n.IsReroute);
}
