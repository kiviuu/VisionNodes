namespace VisionNodes.Core.History;

/// <summary>
/// Bounded undo/redo stacks.
/// Ported from SmartExchanger (History/UndoRedoManager.cs) with small fixes:
/// capacity must be at least 1 and trimming logic is shared.
/// </summary>
/// <remarks>
/// Not thread-safe on purpose: history is an editor concern and is only touched
/// from the UI thread. The batch pipeline never uses it.
/// </remarks>
public sealed class UndoRedoManager
{
    // LinkedList instead of Stack<T>: we need to drop the OLDEST entry when capacity
    // is exceeded (RemoveFirst is O(1)), which Stack<T> cannot do.
    private readonly LinkedList<IUndoableAction> _undoActions = new();
    private readonly LinkedList<IUndoableAction> _redoActions = new();
    private readonly int _capacity;

    public event EventHandler? StateChanged;

    public bool CanUndo => _undoActions.Count > 0;
    public bool CanRedo => _redoActions.Count > 0;
    public string? NextUndoDescription => _undoActions.Last?.Value.Description;
    public string? NextRedoDescription => _redoActions.Last?.Value.Description;

    public UndoRedoManager(int capacity)
    {
        // SmartExchanger accepted 0, which silently discarded every recorded action.
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        _capacity = capacity;
    }

    /// <summary>
    /// Records an action that the editor has ALREADY performed.
    /// Any pending redo history becomes invalid and is cleared.
    /// </summary>
    public void RecordExecuted(IUndoableAction action)
    {
        ArgumentNullException.ThrowIfNull(action);
        _redoActions.Clear();
        _undoActions.AddLast(action);
        TrimUndoToCapacity();
        RaiseStateChanged();
    }

    public void ClearRedo()
    {
        if (_redoActions.Count == 0)
        {
            return;
        }
        _redoActions.Clear();
        RaiseStateChanged();
    }

    public void Undo()
    {
        if (_undoActions.Last is null)
        {
            return;
        }

        var action = _undoActions.Last.Value;
        _undoActions.RemoveLast();
        try
        {
            action.Undo();
            _redoActions.AddLast(action);
        }
        catch
        {
            // Put the action back so the history stays consistent with what the user sees.
            _undoActions.AddLast(action);
            RaiseStateChanged();
            throw;
        }
        RaiseStateChanged();
    }

    public void Redo()
    {
        if (_redoActions.Last is null)
        {
            return;
        }

        var action = _redoActions.Last.Value;
        _redoActions.RemoveLast();
        try
        {
            action.Redo();
            _undoActions.AddLast(action);
            TrimUndoToCapacity();
        }
        catch
        {
            _redoActions.AddLast(action);
            RaiseStateChanged();
            throw;
        }
        RaiseStateChanged();
    }

    public void Clear()
    {
        bool hadEntries = _undoActions.Count > 0 || _redoActions.Count > 0;
        _undoActions.Clear();
        _redoActions.Clear();
        if (hadEntries)
        {
            RaiseStateChanged();
        }
    }

    private void TrimUndoToCapacity()
    {
        while (_undoActions.Count > _capacity)
        {
            _undoActions.RemoveFirst();
        }
    }

    private void RaiseStateChanged() => StateChanged?.Invoke(this, EventArgs.Empty);
}
