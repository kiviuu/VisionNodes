namespace VisionNodes.Core.History;

/// <summary>
/// A single reversible editor operation.
/// Ported from SmartExchanger (History/IUndoableAction.cs).
/// </summary>
public interface IUndoableAction
{
    /// <summary>Human-readable label, e.g. shown as "Undo: Move nodes".</summary>
    string Description { get; }

    void Undo();

    void Redo();
}
