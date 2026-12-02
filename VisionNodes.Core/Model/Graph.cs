namespace VisionNodes.Core.Model;

/// <summary>
/// Definition of a processing pipeline: a set of nodes and the connections between them.
/// </summary>
/// <remarks>
/// <para>
/// The graph enforces its rules on every change, so it can never be in an invalid state:
/// every connection goes from an existing output to an existing input of a compatible type,
/// each input has at most one incoming connection, and there are no cycles.
/// (Outputs may fan out to any number of inputs.)
/// </para>
/// <para>
/// Not thread-safe: the graph is edited from the UI thread only. Evaluation (later step)
/// will work on a read-only snapshot, so a background computation never sees a graph
/// that is being modified at the same time.
/// </para>
/// <para>
/// Two kinds of errors, two mechanisms:
/// <list type="bullet">
/// <item>user errors (wrong wire) -> <see cref="ConnectResult"/>,</item>
/// <item>programmer errors (null, node from outside this graph, duplicate id) -> exceptions.</item>
/// </list>
/// </para>
/// </remarks>
public sealed class Graph
{
    // Two structures for nodes: the list keeps insertion order (stable order in saved
    // files and in the UI), the dictionary gives O(1) lookup by id. Dictionary enumeration
    // order is not guaranteed after removals, so it cannot replace the list.
    private readonly List<Node> _nodes = new();
    private readonly Dictionary<Guid, Node> _nodesById = new();

    // A plain list with linear scans. A typical graph has tens of connections, so extra
    // indexes would only add bookkeeping that must be kept in sync (a classic bug source).
    private readonly List<Connection> _connections = new();

    public IReadOnlyList<Node> Nodes => _nodes;

    public IReadOnlyList<Connection> Connections => _connections;

    /// <summary>
    /// Adds a node and returns it. Generic so the caller keeps the concrete type:
    /// <c>var blur = graph.AddNode(new GaussianBlurNode());</c>
    /// </summary>
    public TNode AddNode<TNode>(TNode node) where TNode : Node
    {
        ArgumentNullException.ThrowIfNull(node);

        if (_nodesById.ContainsKey(node.Id))
        {
            throw new InvalidOperationException($"The graph already contains a node with id '{node.Id}'.");
        }

        _nodes.Add(node);
        _nodesById.Add(node.Id, node);
        return node;
    }

    /// <summary>
    /// Removes a node together with all its connections.
    /// Returns the removed connections, so undo can put them back.
    /// </summary>
    public IReadOnlyList<Connection> RemoveNode(Guid nodeId)
    {
        Node node = GetNode(nodeId, nameof(nodeId));

        // Remove connections first: a connection must never point to a missing node,
        // not even for a moment.
        var removed = _connections
            .Where(c => c.SourceNodeId == nodeId || c.TargetNodeId == nodeId)
            .ToList();
        _connections.RemoveAll(c => c.SourceNodeId == nodeId || c.TargetNodeId == nodeId);

        _nodes.Remove(node);
        _nodesById.Remove(nodeId);
        return removed;
    }

    public Node? FindNode(Guid nodeId) => _nodesById.GetValueOrDefault(nodeId);

    /// <summary>
    /// Creates an immutable copy for evaluation. Call it on the thread that edits the graph
    /// (the UI thread), BEFORE handing work to a background thread.
    /// </summary>
    public GraphSnapshot CreateSnapshot() =>
        new(_nodes.Select(n => n.CreateSnapshot()).ToList(), _connections.ToList());

    /// <summary>
    /// Checks whether a connection would be accepted, WITHOUT changing the graph.
    /// Intended for live feedback while the user drags a wire.
    /// </summary>
    public ConnectResult CanConnect(Guid sourceNodeId, string sourcePortId, Guid targetNodeId, string targetPortId,
        bool replaceExisting = false) =>
        Check(sourceNodeId, sourcePortId, targetNodeId, targetPortId, replaceExisting);

    /// <summary>
    /// Connects an output to an input if all rules allow it.
    /// </summary>
    /// <param name="replaceExisting">
    /// When the target input is already connected: false rejects the new wire,
    /// true replaces the old one (the usual behaviour of node editors when you drop
    /// a wire on an occupied input). The replaced connection is reported in the result.
    /// </param>
    public ConnectResult Connect(Guid sourceNodeId, string sourcePortId, Guid targetNodeId, string targetPortId,
        bool replaceExisting = false)
    {
        ConnectResult result = Check(sourceNodeId, sourcePortId, targetNodeId, targetPortId, replaceExisting);
        if (!result.IsSuccess)
        {
            return result;
        }

        if (result.Replaced is not null)
        {
            _connections.Remove(result.Replaced);
        }
        _connections.Add(result.Connection!);
        return result;
    }

    /// <summary>Removes a connection. Returns false if it did not exist.</summary>
    public bool Disconnect(Connection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        // Works thanks to record value equality: a freshly created Connection with the
        // same fields finds and removes the stored one.
        return _connections.Remove(connection);
    }

    /// <summary>Returns the connection feeding the given input, or null if the input is free.</summary>
    public Connection? GetInputConnection(Guid nodeId, string inputPortId) =>
        _connections.FirstOrDefault(c => c.TargetNodeId == nodeId &&
                                         string.Equals(c.TargetPortId, inputPortId, StringComparison.Ordinal));

    private ConnectResult Check(Guid sourceNodeId, string sourcePortId, Guid targetNodeId, string targetPortId,
        bool replaceExisting)
    {
        // Programmer errors first -> exceptions.
        Node source = GetNode(sourceNodeId, nameof(sourceNodeId));
        Node target = GetNode(targetNodeId, nameof(targetNodeId));
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePortId);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPortId);

        // User errors -> results. The order goes from cheapest/most obvious to most expensive,
        // so the user sees the most relevant reason (and the cycle search runs last).
        if (sourceNodeId == targetNodeId)
        {
            return ConnectResult.Failure(ConnectionError.SameNode, "A node cannot be connected to itself.");
        }

        PortDefinition? output = source.FindOutput(sourcePortId);
        if (output is null)
        {
            return ConnectResult.Failure(ConnectionError.SourcePortNotFound,
                $"Node '{source.GetType().Name}' has no output port '{sourcePortId}'.");
        }

        PortDefinition? input = target.FindInput(targetPortId);
        if (input is null)
        {
            return ConnectResult.Failure(ConnectionError.TargetPortNotFound,
                $"Node '{target.GetType().Name}' has no input port '{targetPortId}'.");
        }

        // The CURRENT type of the output, which for a "follows its input" output depends on the graph.
        PortType outputType = GetOutputType(sourceNodeId, sourcePortId);
        if (!outputType.CanConnectTo(input.Type))
        {
            return ConnectResult.Failure(ConnectionError.IncompatibleTypes,
                $"Output '{output.DisplayName}' ({outputType}) cannot be connected to input '{input.DisplayName}' ({input.Type}).");
        }

        var connection = new Connection(sourceNodeId, sourcePortId, targetNodeId, targetPortId);
        Connection? existing = GetInputConnection(targetNodeId, targetPortId);

        if (existing == connection) // record ==: compares values, not references
        {
            return ConnectResult.Failure(ConnectionError.AlreadyExists, "These ports are already connected.");
        }

        if (existing is not null && !replaceExisting)
        {
            return ConnectResult.Failure(ConnectionError.TargetAlreadyConnected,
                $"Input '{input.DisplayName}' is already connected.");
        }

        // Adding source -> target closes a cycle exactly when target can already reach source.
        // The replaced connection (if any) ENTERS target, so it can never lie on a path that
        // STARTS at target; that is why we do not need to exclude it from the search.
        if (IsReachable(from: targetNodeId, to: sourceNodeId))
        {
            return ConnectResult.Failure(ConnectionError.WouldCreateCycle,
                "This connection would create a cycle.");
        }

        // Last (and only after the cycle check - resolving types walks the wires upstream and would
        // never end on a cycle): the new wire may WIDEN outputs that follow this input, further down
        // the graph - colour into a blur that feeds Otsu. Such a change is rejected, not "repaired"
        // by silently deleting wires: the graph stays valid and the user sees why.
        if (FindConnectionBrokenBy(connection, existing) is { } problem)
        {
            return ConnectResult.Failure(ConnectionError.BreaksDownstreamTypes, problem);
        }

        return ConnectResult.Success(connection, existing);
    }

    /// <summary>
    /// Current type of an output. For a fixed output its declared type; for an output that follows an
    /// input (e.g. Gaussian blur) the type resulting from what is connected upstream.
    /// </summary>
    public PortType GetOutputType(Guid nodeId, string outputPortId) =>
        OutputTypes.Resolve(id => GetNode(id, nameof(nodeId)), GetInputConnection, nodeId, outputPortId);

    /// <summary>
    /// Bypasses a node (or turns its bypass off) - unless that would break a wire further down: a bypassed node
    /// passes its INPUT data on, which may be of another type than its normal result (a bypassed Grayscale
    /// passes colour into an Otsu threshold that needs gray). Then nothing changes and
    /// <paramref name="problem"/> says why. The same rule as for connecting: the graph never becomes invalid.
    /// </summary>
    /// <returns>True when the node now has the wanted state.</returns>
    public bool TrySetBypassed(Guid nodeId, bool bypassed, out string? problem)
    {
        Node node = GetNode(nodeId, nameof(nodeId));
        problem = null;
        if (node.IsBypassed == bypassed)
        {
            return true;
        }

        // Check on a COPY with the new state ("what if"): the real node changes only when everything fits.
        Node changed = node.WithBypass(bypassed);
        string? broken = FindBrokenWire(id => id == nodeId ? changed : _nodesById[id], GetInputConnection, ignore: null);
        if (broken is not null)
        {
            problem = $"{(bypassed ? "Cannot bypass" : "Cannot turn off the bypass of")} '{node.GetType().Name}'. {broken}";
            return false;
        }
        node.IsBypassed = bypassed;
        return true;
    }

    /// <summary>
    /// Re-checks every existing wire AS IF <paramref name="added"/> were connected (and
    /// <paramref name="replaced"/> removed). Returns a description of the first wire that would become
    /// invalid, or null if all stay valid.
    /// </summary>
    private string? FindConnectionBrokenBy(Connection added, Connection? replaced)
    {
        // "What feeds this input?" - with the hypothetical wire in place of the real one.
        Connection? Feeding(Guid nodeId, string portId) =>
            nodeId == added.TargetNodeId && portId == added.TargetPortId ? added : GetInputConnection(nodeId, portId);

        return FindBrokenWire(id => _nodesById[id], Feeding, ignore: replaced);
    }

    /// <summary>
    /// The first existing wire whose source type no longer fits its target in a "what if" view of the graph
    /// (nodes from <paramref name="findNode"/>, wires from <paramref name="feeding"/>), described for the user;
    /// null when all of them fit.
    /// </summary>
    /// <param name="ignore">A wire that will be removed anyway (not checked).</param>
    private string? FindBrokenWire(Func<Guid, Node> findNode, Func<Guid, string, Connection?> feeding, Connection? ignore)
    {
        foreach (Connection wire in _connections)
        {
            if (wire == ignore)
            {
                continue; // will be removed anyway
            }
            PortType type = OutputTypes.Resolve(findNode, feeding, wire.SourceNodeId, wire.SourcePortId);
            Node target = _nodesById[wire.TargetNodeId];
            PortDefinition input = target.FindInput(wire.TargetPortId)!;
            if (!type.CanConnectTo(input.Type))
            {
                Node source = _nodesById[wire.SourceNodeId];
                return $"This would turn the output of '{source.GetType().Name}' into {type}, but it feeds " +
                       $"'{input.DisplayName}' of '{target.GetType().Name}', which needs {input.Type}.";
            }
        }
        return null;
    }

    /// <summary>
    /// Depth-first search along connection directions: can data flow from <paramref name="from"/> to <paramref name="to"/>?
    /// </summary>
    private bool IsReachable(Guid from, Guid to)
    {
        // Iterative DFS with an explicit stack instead of recursion: no risk of
        // StackOverflowException on long chains, and easy to step through in the debugger.
        var visited = new HashSet<Guid>();
        var stack = new Stack<Guid>();
        stack.Push(from);

        while (stack.Count > 0)
        {
            Guid current = stack.Pop();
            if (current == to)
            {
                return true;
            }
            // HashSet.Add returns false if already present: one call = check + mark.
            if (!visited.Add(current))
            {
                continue;
            }
            foreach (Connection c in _connections)
            {
                if (c.SourceNodeId == current)
                {
                    stack.Push(c.TargetNodeId);
                }
            }
        }
        return false;
    }

    private Node GetNode(Guid nodeId, string paramName) =>
        _nodesById.TryGetValue(nodeId, out Node? node)
            ? node
            : throw new ArgumentException($"Node '{nodeId}' does not belong to this graph.", paramName);
}
