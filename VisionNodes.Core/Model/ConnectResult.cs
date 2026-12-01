namespace VisionNodes.Core.Model;

/// <summary>Why a connection was rejected.</summary>
/// <remarks>
/// An enum (and not only a message string) so the UI can react to the reason in code,
/// e.g. highlight the port, or show its own localized text.
/// </remarks>
public enum ConnectionError
{
    None,
    SourcePortNotFound,
    TargetPortNotFound,
    SameNode,
    IncompatibleTypes,
    AlreadyExists,
    TargetAlreadyConnected,
    WouldCreateCycle,

    /// <summary>
    /// The wire itself is fine, but it would widen the type of an output further down (an output that
    /// follows its input) so that an existing wire there would no longer be valid.
    /// </summary>
    BreaksDownstreamTypes
}

/// <summary>
/// Outcome of <see cref="Graph.CanConnect"/> / <see cref="Graph.Connect"/>.
/// </summary>
/// <remarks>
/// A rejected connection is an EXPECTED situation (the user dragged a wire to a wrong port),
/// not an exceptional one, so it is reported as a value instead of an exception.
/// That lets the editor call <see cref="Graph.CanConnect"/> on every mouse move while dragging
/// and colour the wire red with a tooltip, without try/catch and without the cost of exceptions.
/// </remarks>
public sealed record ConnectResult
{
    public ConnectionError Error { get; private init; }

    /// <summary>Human-readable reason (English). Null on success.</summary>
    public string? Message { get; private init; }

    /// <summary>The connection that was (or would be) created. Null on failure.</summary>
    public Connection? Connection { get; private init; }

    /// <summary>
    /// Existing connection that was (or would be) removed because the target input was occupied
    /// and <c>replaceExisting</c> was true. Needed by undo to restore the previous wire.
    /// </summary>
    public Connection? Replaced { get; private init; }

    public bool IsSuccess => Error == ConnectionError.None;

    // Private constructor + static factories: the only way to build a result is through
    // Success/Failure, so impossible combinations (e.g. an error AND a connection) cannot exist.
    private ConnectResult() { }

    internal static ConnectResult Success(Connection connection, Connection? replaced) =>
        new() { Connection = connection, Replaced = replaced };

    internal static ConnectResult Failure(ConnectionError error, string message) =>
        new() { Error = error, Message = message };
}
