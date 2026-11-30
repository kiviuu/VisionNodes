namespace VisionNodes.Core.Model;

/// <summary>
/// A wire from an output port of one node to an input port of another node.
/// </summary>
/// <remarks>
/// <para>
/// References nodes by <see cref="Guid"/> (not by <see cref="Node"/> object) for two reasons:
/// it mirrors <c>ConnectionDocument</c>, so saving and loading is a 1:1 copy, and it keeps
/// the connection a plain value. As a record it gets value equality, so two connections
/// with the same four fields are "the same connection", which makes duplicate checks and
/// <see cref="Graph.Disconnect"/> trivial.
/// </para>
/// <para>Direction is fixed: Source is always an OUTPUT port, Target is always an INPUT port.</para>
/// </remarks>
public sealed record Connection(Guid SourceNodeId, string SourcePortId, Guid TargetNodeId, string TargetPortId);
