using System.Collections.Generic;
using System.Linq;
using VisionNodes.Core.Groups;
using VisionNodes.Core.Model;

namespace VisionNodes.App.ViewModels.Editor;

// The parameter sweep's "Apply": a setting from the sweep table written into the graph.
public partial class EditorViewModel
{
    /// <summary>
    /// Writes the setting's values into the nodes - ONE undo step, so Ctrl+Z goes back to what was there before. The
    /// nodes are found in the whole project (groups included): the sweep works on the expanded graph, where the nodes
    /// inside a group are ordinary nodes with the same ids.
    /// </summary>
    public void ApplySweepSetting(IReadOnlyList<SweepSetting> setting)
    {
        var nodes = GraphWalk.AllNodes(_rootGraph).ToDictionary(n => n.Id);
        Edit("Apply sweep setting", () =>
        {
            foreach (SweepSetting value in setting)
            {
                if (nodes.TryGetValue(value.NodeId, out Node? node))
                {
                    value.Parameter.SetValue(node, value.Value);
                }
            }
            // Written behind the panels' backs: every node shown reloads (a group shows its exposed parameters too).
            foreach (NodeViewModel shown in Nodes)
            {
                shown.ReloadParameters();
            }
            RequestRefresh();
        });
        StatusText = "Applied the sweep setting (Ctrl+Z undoes it).";
    }
}
