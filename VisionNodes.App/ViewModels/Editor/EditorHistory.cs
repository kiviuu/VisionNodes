using System;
using Avalonia.Threading;
using VisionNodes.Core.History;

namespace VisionNodes.App.ViewModels.Editor;

/// <summary>
/// Undo/redo for the editor, built on whole-graph SNAPSHOTS (serialized GraphDocuments), plus the
/// "has unsaved changes" flag.
/// </summary>
/// <remarks>
/// <para>
/// Why snapshots instead of one Undo/Redo method per kind of edit (add node, connect, move...)?
/// Every edit is undone the same way - "go back to the previous snapshot" - so there is nothing to get
/// wrong per edit, and new kinds of edits are undoable for free. The cost is memory: a graph document
/// is a few kB of JSON, so even 100 steps are negligible next to one image.
/// SmartExchanger did the same (EditorHistorySnapshot).
/// </para>
/// <para>
/// Snapshots are JSON STRINGS: immutable, cheap to compare ("did anything change?" = string equality)
/// and impossible to modify by accident after being recorded.
/// </para>
/// <para>
/// The history records transitions between consecutive COMMITTED states: it remembers the last
/// committed snapshot, and a commit records (last committed -> current). So an edit only has to say
/// "I am done" - nobody has to capture a "before" state at the start of each edit.
/// </para>
/// </remarks>
public sealed class EditorHistory
{
    private readonly UndoRedoManager _manager = new(capacity: 100);
    private readonly Func<string> _capture;
    private readonly Action<string> _restore;
    private readonly DispatcherTimer _commitTimer;
    private string _committed;
    private string? _saved;
    private string _pendingDescription = "";

    /// <param name="capture">Serializes the current graph (positions and parameters included).</param>
    /// <param name="restore">Rebuilds the editor from a snapshot.</param>
    public EditorHistory(Func<string> capture, Action<string> restore)
    {
        _capture = capture;
        _restore = restore;
        _committed = capture();
        _saved = _committed;

        // Coalescing: dragging a slider changes the parameter dozens of times. Each change restarts
        // this timer, and only when nothing has changed for 500 ms is ONE history entry recorded.
        // DispatcherTimer ticks on the UI thread, so the tick may touch the graph and the ViewModels.
        _commitTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _commitTimer.Tick += (_, _) => FlushPending();

        // The manager moves an action to the redo stack only AFTER its Undo() returned, so CanRedo
        // is correct only once the manager itself reports the change - forward that event too.
        _manager.StateChanged += (_, _) => Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Raised when CanUndo, CanRedo, the descriptions or IsDirty may have changed.</summary>
    public event EventHandler? Changed;

    public bool CanUndo => _manager.CanUndo || _commitTimer.IsEnabled;

    public bool CanRedo => _manager.CanRedo;

    public string? UndoDescription => _commitTimer.IsEnabled ? _pendingDescription : _manager.NextUndoDescription;

    public string? RedoDescription => _manager.NextRedoDescription;

    /// <summary>The graph differs from what was last saved (or was never saved).</summary>
    public bool IsDirty => _commitTimer.IsEnabled || _committed != _saved;

    /// <summary>Records the edit that has just been made. Use for discrete edits (add, delete, connect...).</summary>
    public void Commit(string description)
    {
        FlushPending();
        CommitNow(description);
    }

    /// <summary>Records the edit a moment later, merged with further edits of the same burst (parameters).</summary>
    public void CommitLater(string description)
    {
        _pendingDescription = description;
        _commitTimer.Stop();
        _commitTimer.Start();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Records a pending burst NOW. Called before every other edit, so a parameter change and a
    /// following "delete node" end up as two separate undo steps, not one mixed step.
    /// </summary>
    public void FlushPending()
    {
        if (!_commitTimer.IsEnabled)
        {
            return;
        }
        _commitTimer.Stop();
        CommitNow(_pendingDescription);
    }

    public void Undo()
    {
        FlushPending(); // a burst still in the timer is the newest step: undo that one
        _manager.Undo();
    }

    public void Redo() => _manager.Redo();

    /// <summary>Starts a fresh history (new or opened document).</summary>
    public void Reset(bool markSaved)
    {
        _commitTimer.Stop();
        _manager.Clear();
        _committed = _capture();
        _saved = markSaved ? _committed : null;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The current state has just been written to disk.</summary>
    public void MarkSaved()
    {
        FlushPending();
        _saved = _committed;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void CommitNow(string description)
    {
        string current = _capture();
        if (current == _committed)
        {
            return; // e.g. a node "drag" that ended where it started: nothing to undo
        }
        _manager.RecordExecuted(new SnapshotAction(this, description, _committed, current));
        _committed = current;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void RestoreTo(string snapshot)
    {
        _restore(snapshot);
        _committed = snapshot;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>One undo step: the snapshots before and after an edit.</summary>
    private sealed class SnapshotAction(EditorHistory history, string description, string before, string after)
        : IUndoableAction
    {
        public string Description => description;

        public void Undo() => history.RestoreTo(before);

        public void Redo() => history.RestoreTo(after);
    }
}
