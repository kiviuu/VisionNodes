namespace VisionNodes.Core.Layout;

/// <summary>A box to place: a node (or a whole frame treated as one block). Sizes in canvas units.</summary>
/// <param name="CurrentY">Where it is now - the starting order inside a column, so the result resembles the old layout.</param>
public sealed record LayoutItem(Guid Id, double Width, double Height, double CurrentY = 0);

/// <summary>A wire between two items.</summary>
/// <param name="SourceOffset">How far below the source's top edge the wire leaves it (its output connector).</param>
/// <param name="TargetOffset">How far below the target's top edge the wire enters it (its input connector).</param>
public sealed record LayoutEdge(Guid Source, Guid Target, double SourceOffset = 0, double TargetOffset = 0);

/// <summary>Top-left corner of a placed item.</summary>
public readonly record struct LayoutPosition(double X, double Y);

/// <summary>
/// Automatic "layered" layout of a node graph: data flows left to right in columns, wires as straight and as
/// little crossed as practical. Pure geometry - no UI types - so it is testable and the editor only supplies
/// sizes and applies the result.
/// </summary>
/// <remarks>
/// <para>The classic Sugiyama scheme, in a light version:</para>
/// <list type="number">
/// <item><b>Cycles</b> - a node graph has none, but the editor also lays out FRAMES as single blocks, and two
/// blocks can feed each other. Wires that close a cycle are reversed for the layout only.</item>
/// <item><b>Columns</b> - longest path from the sources: every item one column right of its rightmost input.
/// Then items are pulled right next to their consumers (a Load image used only at the end of a chain stands
/// right before it, not in column 0 with a long wire).</item>
/// <item><b>Order inside a column</b> - barycenter heuristic: an item goes to the average position of its
/// neighbours in the previous column (sweeps left -> right, then right -> left, a few times). This removes most
/// crossings; finding the minimum is NP-hard, so nobody does it exactly.</item>
/// <item><b>Heights</b> - every item wants its wires horizontal (its input connector at the height of the
/// output feeding it). Items keep their order and a gap; the wishes are met as well as the gaps allow
/// (the average of a packing from the top and one from the bottom - both valid, so their average is too).</item>
/// </list>
/// </remarks>
public static class LayeredLayout
{
    // How many sweeps refine the order and the heights. More gives little on graphs of tens of nodes.
    private const int OrderSweeps = 4;
    private const int HeightSweeps = 3;

    /// <summary>Places the items; positions start at (0, 0) (the caller shifts them where it wants).</summary>
    /// <param name="columnGap">Horizontal space between columns (room for the wires to be seen).</param>
    /// <param name="rowGap">Vertical space between items in one column.</param>
    public static IReadOnlyDictionary<Guid, LayoutPosition> Arrange(IReadOnlyList<LayoutItem> items,
        IEnumerable<LayoutEdge> edges, double columnGap = 80, double rowGap = 40)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(edges);
        if (items.Count == 0)
        {
            return new Dictionary<Guid, LayoutPosition>();
        }

        Dictionary<Guid, LayoutItem> byId = items.ToDictionary(i => i.Id);
        // Only wires between two of the items, no loops; one wire per pair is enough for the layout.
        List<LayoutEdge> wires = edges
            .Where(e => e.Source != e.Target && byId.ContainsKey(e.Source) && byId.ContainsKey(e.Target))
            .DistinctBy(e => (e.Source, e.Target))
            .ToList();

        // Items in their current top-to-bottom order: every later step is deterministic and starts from it.
        List<LayoutItem> ordered = items.OrderBy(i => i.CurrentY).ToList();
        List<LayoutEdge> flow = WithoutCycles(ordered, wires);

        Dictionary<Guid, int> column = Columns(ordered, flow);
        List<List<Guid>> columns = OrderInColumns(ordered, flow, column);
        Dictionary<Guid, double> top = Heights(columns, flow, byId, rowGap);

        // X: each column as wide as its widest item.
        var result = new Dictionary<Guid, LayoutPosition>();
        double x = 0;
        foreach (List<Guid> ids in columns)
        {
            foreach (Guid id in ids)
            {
                result[id] = new LayoutPosition(x, top[id]);
            }
            x += ids.Max(id => byId[id].Width) + columnGap;
        }

        // Start at y = 0 (the heights were free to go negative while wires were straightened).
        double minY = result.Values.Min(p => p.Y);
        return result.ToDictionary(p => p.Key, p => p.Value with { Y = p.Value.Y - minY });
    }

    /// <summary>
    /// The wires with every wire that closes a cycle turned around (depth-first search: a wire back to an item
    /// still on the search path is such a wire). Without cycles the result is the input itself.
    /// </summary>
    private static List<LayoutEdge> WithoutCycles(List<LayoutItem> ordered, List<LayoutEdge> wires)
    {
        ILookup<Guid, LayoutEdge> outgoing = wires.ToLookup(e => e.Source);
        var state = new Dictionary<Guid, int>(); // missing = not visited, 1 = on the path, 2 = done
        var reversed = new HashSet<LayoutEdge>();

        foreach (LayoutItem start in ordered)
        {
            if (state.ContainsKey(start.Id))
            {
                continue;
            }
            // Iterative DFS (no recursion depth limits): the stack holds (item, its next outgoing wire index).
            var stack = new Stack<(Guid Id, int Next)>();
            stack.Push((start.Id, 0));
            state[start.Id] = 1;
            while (stack.Count > 0)
            {
                (Guid id, int next) = stack.Pop();
                LayoutEdge[] edges = outgoing[id].ToArray();
                if (next >= edges.Length)
                {
                    state[id] = 2;
                    continue;
                }
                stack.Push((id, next + 1));
                LayoutEdge edge = edges[next];
                switch (state.GetValueOrDefault(edge.Target))
                {
                    case 0:
                        state[edge.Target] = 1;
                        stack.Push((edge.Target, 0));
                        break;
                    case 1:
                        reversed.Add(edge); // back to the current path: closes a cycle
                        break;
                }
            }
        }
        return wires
            .Select(e => reversed.Contains(e)
                ? new LayoutEdge(e.Target, e.Source, e.TargetOffset, e.SourceOffset)
                : e)
            .ToList();
    }

    /// <summary>Column of every item: longest path from the sources, then pulled right towards its consumers.</summary>
    private static Dictionary<Guid, int> Columns(List<LayoutItem> ordered, List<LayoutEdge> flow)
    {
        ILookup<Guid, Guid> inputs = flow.ToLookup(e => e.Target, e => e.Source);
        ILookup<Guid, Guid> outputs = flow.ToLookup(e => e.Source, e => e.Target);

        // Kahn's algorithm gives a topological order (the flow has no cycles any more).
        Dictionary<Guid, int> waiting = ordered.ToDictionary(i => i.Id, i => inputs[i.Id].Count());
        var queue = new Queue<Guid>(ordered.Where(i => waiting[i.Id] == 0).Select(i => i.Id));
        var topological = new List<Guid>();
        while (queue.Count > 0)
        {
            Guid id = queue.Dequeue();
            topological.Add(id);
            foreach (Guid next in outputs[id])
            {
                if (--waiting[next] == 0)
                {
                    queue.Enqueue(next);
                }
            }
        }

        var column = new Dictionary<Guid, int>();
        foreach (Guid id in topological)
        {
            column[id] = inputs[id].Select(source => column[source] + 1).DefaultIfEmpty(0).Max();
        }
        // Pull right: an item right before its leftmost consumer. Done from the end, so a whole branch moves.
        // Moving right never breaks "left of the consumers", and the item is still right of its inputs.
        for (int i = topological.Count - 1; i >= 0; i--)
        {
            Guid id = topological[i];
            if (outputs[id].Any())
            {
                column[id] = Math.Max(column[id], outputs[id].Min(next => column[next]) - 1);
            }
        }
        return column;
    }

    /// <summary>The columns, each ordered top to bottom (barycenter sweeps).</summary>
    private static List<List<Guid>> OrderInColumns(List<LayoutItem> ordered, List<LayoutEdge> flow, Dictionary<Guid, int> column)
    {
        int count = column.Values.Max() + 1;
        // Start: the current top-to-bottom order of the canvas.
        List<List<Guid>> columns = Enumerable.Range(0, count)
            .Select(c => ordered.Where(i => column[i.Id] == c).Select(i => i.Id).ToList())
            .ToList();

        ILookup<Guid, LayoutEdge> incoming = flow.ToLookup(e => e.Target);
        ILookup<Guid, LayoutEdge> outgoing = flow.ToLookup(e => e.Source);

        for (int sweep = 0; sweep < OrderSweeps; sweep++)
        {
            Dictionary<Guid, double> position = Positions(columns);
            // Left -> right: by where the inputs are. A wire from a LOWER output of the source counts a bit
            // lower, so the consumer of a node's first output ends up above the consumer of its second one.
            for (int c = 1; c < count; c++)
            {
                columns[c] = Sort(columns[c], position, id => incoming[id].Select(e => position[e.Source] + Slot(e.SourceOffset)));
                Renumber(columns[c], position);
            }
            // Right -> left: by where the consumers are - and into which input: of two sources feeding inputs
            // A and B of one node, the one for A ends up above.
            for (int c = count - 2; c >= 0; c--)
            {
                columns[c] = Sort(columns[c], position, id => outgoing[id].Select(e => position[e.Target] + Slot(e.TargetOffset)));
                Renumber(columns[c], position);
            }
        }
        return columns;

        // A connector further down the side shifts the position a little (less than one place).
        static double Slot(double offset) => Math.Clamp(offset / 1000, 0, 0.5);
    }

    private static List<Guid> Sort(List<Guid> ids, Dictionary<Guid, double> position, Func<Guid, IEnumerable<double>> neighbours) =>
        ids.Select(id => (id, key: neighbours(id).DefaultIfEmpty(position[id]).Average()))
            .OrderBy(x => x.key)
            .ThenBy(x => position[x.id]) // ties: keep the current order (OrderBy is stable, this says it)
            .Select(x => x.id)
            .ToList();

    private static Dictionary<Guid, double> Positions(List<List<Guid>> columns)
    {
        var position = new Dictionary<Guid, double>();
        foreach (List<Guid> ids in columns)
        {
            Renumber(ids, position);
        }
        return position;
    }

    private static void Renumber(List<Guid> ids, Dictionary<Guid, double> position)
    {
        for (int i = 0; i < ids.Count; i++)
        {
            position[ids[i]] = i;
        }
    }

    /// <summary>Top edge of every item: wires as horizontal as the order and the gaps allow.</summary>
    private static Dictionary<Guid, double> Heights(List<List<Guid>> columns, List<LayoutEdge> flow,
        Dictionary<Guid, LayoutItem> byId, double rowGap)
    {
        // Start: every column stacked from 0.
        var top = new Dictionary<Guid, double>();
        foreach (List<Guid> ids in columns)
        {
            double y = 0;
            foreach (Guid id in ids)
            {
                top[id] = y;
                y += byId[id].Height + rowGap;
            }
        }

        ILookup<Guid, LayoutEdge> incoming = flow.ToLookup(e => e.Target);
        ILookup<Guid, LayoutEdge> outgoing = flow.ToLookup(e => e.Source);

        // Where an item wants its top so that a wire is horizontal: the source connector's height minus how far
        // down the target's connector is (and the other way round for the item's consumers).
        IEnumerable<double> FromInputs(Guid id) => incoming[id].Select(e => top[e.Source] + e.SourceOffset - e.TargetOffset);
        IEnumerable<double> FromOutputs(Guid id) => outgoing[id].Select(e => top[e.Target] + e.TargetOffset - e.SourceOffset);

        for (int sweep = 0; sweep < HeightSweeps; sweep++)
        {
            for (int c = 1; c < columns.Count; c++)
            {
                Pack(columns[c], id => FromInputs(id), top, byId, rowGap);
            }
            for (int c = columns.Count - 2; c >= 0; c--)
            {
                Pack(columns[c], id => FromOutputs(id), top, byId, rowGap);
            }
        }
        // Last pass: both sides count, so an item between two others ends up between them.
        for (int c = 0; c < columns.Count; c++)
        {
            Pack(columns[c], id => FromInputs(id).Concat(FromOutputs(id)), top, byId, rowGap);
        }
        return top;
    }

    /// <summary>
    /// Sets the tops of one column: each as close to its wish as possible, keeping the order and the gaps.
    /// </summary>
    /// <remarks>
    /// Packing from the top (each item at its wish or right below the previous one) pushes a crowded column
    /// DOWN; packing from the bottom pushes it UP. Both keep order and gaps, and so does their average - which
    /// spreads the crowd evenly around the wishes.
    /// </remarks>
    private static void Pack(List<Guid> ids, Func<Guid, IEnumerable<double>> wishes, Dictionary<Guid, double> top,
        Dictionary<Guid, LayoutItem> byId, double rowGap)
    {
        int n = ids.Count;
        double[] wish = ids.Select(id => wishes(id).DefaultIfEmpty(top[id]).Average()).ToArray();
        double[] height = ids.Select(id => byId[id].Height).ToArray();

        var down = new double[n];
        for (int i = 0; i < n; i++)
        {
            down[i] = i == 0 ? wish[i] : Math.Max(wish[i], down[i - 1] + height[i - 1] + rowGap);
        }
        var up = new double[n];
        for (int i = n - 1; i >= 0; i--)
        {
            up[i] = i == n - 1 ? wish[i] : Math.Min(wish[i], up[i + 1] - rowGap - height[i]);
        }
        for (int i = 0; i < n; i++)
        {
            top[ids[i]] = (down[i] + up[i]) / 2;
        }
    }
}
