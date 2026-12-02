using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using CommunityToolkit.Mvvm.Input;
using VisionNodes.Core.Layout;

namespace VisionNodes.App.ViewModels.Editor;

// "Arrange nodes" (Ctrl+L): automatic layout of the selection, or of everything - only when the user asks.
public partial class EditorViewModel
{
    // Room between columns (the wires must stay visible) and between nodes in a column.
    private const double ArrangeColumnGap = 90, ArrangeRowGap = 40;

    // Where a connector sits below a node's top edge when the view has not measured it yet: the header, then
    // one row per port (Nodify's default look).
    private const double FirstPortOffset = 50, PortRowHeight = 26;

    /// <summary>
    /// Lays out the selected nodes (two or more, or the content of selected frames) - or, with less selected,
    /// the whole graph: columns from left to right in the direction of the data, wires straight and with few
    /// crossings (Core: <see cref="LayeredLayout"/>). One undo step.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Frames stay BLOCKS: a frame whose nodes are all being arranged is laid out inside first, then placed as
    /// one big item with the other nodes, and finally fitted around its content. So frames never end up
    /// overlapping, and nodes never wander out of their frame (or into a foreign one).
    /// </para>
    /// <para>
    /// The arranged part keeps its top-left corner, so it does not jump away from where the user is looking.
    /// </para>
    /// </remarks>
    [RelayCommand]
    private void ArrangeNodes()
    {
        List<FrameViewModel> selectedFrames = SelectedItems.OfType<FrameViewModel>().ToList();
        List<NodeViewModel> selectedNodes = SelectedNodes.ToList();
        bool everything = selectedFrames.Count == 0 && selectedNodes.Count < 2;
        HashSet<NodeViewModel> nodes = everything
            ? Nodes.ToHashSet()
            : selectedNodes.Concat(Nodes.Where(n => selectedFrames.Any(f => f.Contains(n.Location)))).ToHashSet();
        if (nodes.Count < 2)
        {
            StatusText = "Nothing to arrange: there are fewer than two nodes.";
            return;
        }

        Dictionary<NodeViewModel, Size> sizes = SizesForLayout(nodes);

        // Which frame each node belongs to: the smallest one around its corner (frames may lie inside frames).
        // ALL nodes are looked at: a frame is a block only if EVERY node in it is being arranged.
        Dictionary<FrameViewModel, List<NodeViewModel>> blocks = Nodes
            .Select(n => (Node: n, Frame: Frames.Where(f => f.Contains(n.Location)).MinBy(f => f.Size.Width * f.Size.Height)))
            .Where(x => x.Frame is not null)
            .GroupBy(x => x.Frame!, x => x.Node)
            .Where(g => g.All(nodes.Contains))
            .ToDictionary(g => g.Key, g => g.ToList());
        Dictionary<NodeViewModel, FrameViewModel> blockOf = blocks
            .SelectMany(b => b.Value.Select(n => (Node: n, Frame: b.Key)))
            .ToDictionary(x => x.Node, x => x.Frame);

        List<ConnectionViewModel> wires = Connections.Where(c => nodes.Contains(c.Source.Node) && nodes.Contains(c.Target.Node)).ToList();

        // 1. Inside every block: its own little layout, which also gives the block's size.
        var inner = new Dictionary<NodeViewModel, Point>();
        var blockSizes = new Dictionary<FrameViewModel, Size>();
        foreach ((FrameViewModel frame, List<NodeViewModel> members) in blocks)
        {
            HashSet<NodeViewModel> memberSet = members.ToHashSet();
            IReadOnlyDictionary<Guid, LayoutPosition> placed = LayeredLayout.Arrange(
                members.Select(n => new LayoutItem(n.Node.Id, sizes[n].Width, sizes[n].Height, n.Location.Y)).ToList(),
                wires.Where(w => memberSet.Contains(w.Source.Node) && memberSet.Contains(w.Target.Node))
                    .Select(w => new LayoutEdge(w.Source.Node.Node.Id, w.Target.Node.Node.Id, PortOffset(w.Source, sizes), PortOffset(w.Target, sizes))),
                ArrangeColumnGap, ArrangeRowGap);
            foreach (NodeViewModel node in members)
            {
                inner[node] = new Point(placed[node.Node.Id].X, placed[node.Node.Id].Y);
            }
            Rect content = members.Select(n => new Rect(inner[n], sizes[n])).Aggregate((a, b) => a.Union(b));
            blockSizes[frame] = new Size(content.Width + 2 * FramePadding, content.Height + 2 * FramePadding + FrameHeader);
        }

        // 2. Everything together: free nodes and blocks. A wire to a node inside a block becomes a wire to the
        // block, entering at that node's connector height (block top + title bar + padding + node + connector).
        List<NodeViewModel> freeNodes = nodes.Where(n => !blockOf.ContainsKey(n)).ToList();
        List<LayoutItem> items = freeNodes
            .Select(n => new LayoutItem(n.Node.Id, sizes[n].Width, sizes[n].Height, n.Location.Y))
            .Concat(blocks.Keys.Select(f => new LayoutItem(f.Id, blockSizes[f].Width, blockSizes[f].Height, f.Location.Y)))
            .ToList();
        Guid OwnerId(NodeViewModel n) => blockOf.TryGetValue(n, out FrameViewModel? f) ? f.Id : n.Node.Id;
        double OffsetInOwner(ConnectorViewModel c) => PortOffset(c, sizes)
            + (blockOf.ContainsKey(c.Node) ? FramePadding + FrameHeader + inner[c.Node].Y : 0);
        IReadOnlyDictionary<Guid, LayoutPosition> layout = LayeredLayout.Arrange(items,
            wires.Select(w => new LayoutEdge(OwnerId(w.Source.Node), OwnerId(w.Target.Node), OffsetInOwner(w.Source), OffsetInOwner(w.Target))),
            ArrangeColumnGap, ArrangeRowGap);

        // 3. Apply, keeping the top-left corner of what was arranged.
        IEnumerable<Point> oldCorners = freeNodes.Select(n => n.Location).Concat(blocks.Keys.Select(f => f.Location));
        var origin = new Point(oldCorners.Min(p => p.X), oldCorners.Min(p => p.Y));
        Edit("Arrange nodes", () =>
        {
            foreach (NodeViewModel node in freeNodes)
            {
                node.Location = origin + new Point(layout[node.Node.Id].X, layout[node.Node.Id].Y);
            }
            foreach ((FrameViewModel frame, List<NodeViewModel> members) in blocks)
            {
                frame.Location = origin + new Point(layout[frame.Id].X, layout[frame.Id].Y);
                frame.Size = blockSizes[frame];
                var contentCorner = new Point(frame.Location.X + FramePadding, frame.Location.Y + FramePadding + FrameHeader);
                foreach (NodeViewModel node in members)
                {
                    node.Location = contentCorner + inner[node];
                }
            }
        });

        int columns = layout.Values.Select(p => p.X).Distinct().Count();
        StatusText = $"Arranged {nodes.Count} nodes in {columns} column{(columns == 1 ? "" : "s")}" +
                     (blocks.Count == 0 ? "." : $"; {blocks.Count} frame{(blocks.Count == 1 ? " was" : "s were")} kept together.") +
                     " Ctrl+Z undoes it.";
    }

    /// <summary>
    /// How big each node is drawn (measured by the view), with room for a thumbnail that has not arrived yet:
    /// otherwise the nodes would grow into each other as soon as an image flows through them.
    /// </summary>
    private Dictionary<NodeViewModel, Size> SizesForLayout(IReadOnlyCollection<NodeViewModel> nodes)
    {
        IReadOnlyDictionary<NodeViewModel, Rect>? measured = MeasureNodes?.Invoke(nodes);
        return nodes.ToDictionary(n => n, n =>
        {
            Size size = measured is not null && measured.TryGetValue(n, out Rect rect) && rect.Width > 0
                ? rect.Size
                : new Size(EstimatedNodeWidth, EstimatedNodeHeight);
            return n.PreviewOutput is not null && n.Thumbnail is null ? new Size(size.Width, size.Height + ThumbnailAllowance) : size;
        });
    }

    /// <summary>
    /// How far below its node's top edge a connector is: from where the view last drew it (Anchor, canvas
    /// coordinates), or estimated from its row when it was never drawn.
    /// </summary>
    private static double PortOffset(ConnectorViewModel connector, IReadOnlyDictionary<NodeViewModel, Size> sizes)
    {
        double measured = connector.Anchor.Y - connector.Node.Location.Y;
        if (connector.Anchor != default && measured > 0 && measured < sizes[connector.Node].Height)
        {
            return measured;
        }
        IReadOnlyList<ConnectorViewModel> side = connector.IsInput ? connector.Node.Inputs : connector.Node.Outputs;
        int row = Math.Max(0, side.ToList().IndexOf(connector));
        return FirstPortOffset + row * PortRowHeight;
    }
}
