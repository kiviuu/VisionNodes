using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Groups;
using VisionNodes.Core.Model;

namespace VisionNodes.App.ViewModels.Editor;

// The "Profile" tab: fed after every evaluation, and a click on a row leads to the node.
public partial class EditorViewModel
{
    private ProfileViewModel? _profile;

    /// <summary>The minimap in the canvas corner (View > Minimap).</summary>
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty]
    public partial bool ShowMinimap { get; set; } = true;

    /// <summary>
    /// The profile (second tab of the preview column). Created on first use: a field initializer could not pass
    /// <see cref="RevealNode"/> - an initializer runs before the object exists and cannot use its methods.
    /// </summary>
    public ProfileViewModel Profile => _profile ??=
        new ProfileViewModel(RevealNode, SetParallelism, RecomputeAll, _session.MaxParallelism);

    /// <summary>
    /// Nodes computed at the same time by default: half the logical processors (OpenCV already uses threads inside
    /// many nodes - more would mostly fight over the same cores), at most 8 (each running node holds its images).
    /// </summary>
    public static int DefaultParallelism => Math.Clamp(Environment.ProcessorCount / 2, 1, 8);

    /// <summary>
    /// Tools > Settings: the number of nodes computed at once - for the editor and the Profile tab's box, without the
    /// status line (that one is for the box itself).
    /// </summary>
    public void UseNodesAtOnce(int nodes)
    {
        _session.MaxParallelism = nodes;
        if (_profile is not null)
        {
            _profile.NodesAtOnce = nodes; // its handler calls SetParallelism with the same value: nothing more happens
        }
    }

    private void SetParallelism(int nodes)
    {
        if (_session.MaxParallelism == nodes)
        {
            return;
        }
        _session.MaxParallelism = nodes;
        StatusText = nodes == 1
            ? "Nodes are now computed one after another."
            : $"Up to {nodes} independent nodes are now computed at the same time. 'Recompute all' shows the difference.";
    }

    /// <summary>
    /// Profile button: every node computes again. A new parameter version per node (Node.Invalidate) makes the
    /// cache treat every result as outdated - no other state changes, so it is not an undo step.
    /// </summary>
    private void RecomputeAll()
    {
        foreach (Node node in AllNodes(_rootGraph))
        {
            node.Invalidate();
        }
        RequestRefresh();
        StatusText = "Recomputing everything, without the cache.";
    }

    private static IEnumerable<Node> AllNodes(Graph graph) =>
        graph.Nodes.SelectMany(node => node is GroupNode group ? AllNodes(group.Inner).Prepend(node) : [node]);

    /// <summary>After an evaluation: the profile gets the report's timings plus the names (the report has ids only).</summary>
    private void UpdateProfile(EvaluationReport report) => Profile.Update(report, ProfileLabels());

    /// <summary>Every node of the project - groups' content included - with its title and the groups around it.</summary>
    private Dictionary<Guid, NodeLabel> ProfileLabels()
    {
        var labels = new Dictionary<Guid, NodeLabel>();
        Collect(_rootGraph, "");
        return labels;

        void Collect(Graph graph, string where)
        {
            foreach (Node node in graph.Nodes)
            {
                labels[node.Id] = new NodeLabel(TitleOf(node), where);
                if (node is GroupNode group)
                {
                    Collect(group.Inner, where.Length == 0 ? group.Name : $"{where} > {group.Name}");
                }
            }
        }
    }

    /// <summary>
    /// Shows a node on the canvas: opens the groups it lies in (if any), selects it and scrolls it into view.
    /// Used by the profile; works for any node of the project.
    /// </summary>
    public void RevealNode(Guid nodeId)
    {
        if (PathTo(_rootGraph, nodeId) is not { } path)
        {
            return; // deleted meanwhile
        }
        var selection = new HashSet<Guid> { nodeId };
        if (!path.Select(g => g.Id).SequenceEqual(_path.Select(g => g.Id)))
        {
            ShowLevel(path, selection, storeCurrent: true);
        }
        else
        {
            SelectedItems.Clear();
            foreach (NodeViewModel shown in Nodes.Where(n => n.Node.Id == nodeId))
            {
                SelectedItems.Add(shown);
            }
        }
        // Into view, with some room to its upper left (the viewport is in canvas units, the margin in pixels).
        if (Nodes.FirstOrDefault(n => n.Node.Id == nodeId) is { } node)
        {
            ViewportLocation = new Point(node.Location.X - 200 / ViewportZoom, node.Location.Y - 150 / ViewportZoom);
        }
    }

    /// <summary>The groups leading from <paramref name="graph"/> to the node (empty: it is right there); null if absent.</summary>
    private static List<GroupNode>? PathTo(Graph graph, Guid nodeId)
    {
        if (graph.FindNode(nodeId) is not null)
        {
            return [];
        }
        foreach (GroupNode group in graph.Nodes.OfType<GroupNode>())
        {
            if (PathTo(group.Inner, nodeId) is { } inside)
            {
                return [group, .. inside];
            }
        }
        return null;
    }
}
