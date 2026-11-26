using VisionNodes.Core.History;

namespace VisionNodes.Core.Tests.History;

public class UndoRedoManagerTests
{
    // Minimal fake: records calls into a shared log so tests can assert ordering.
    private sealed class FakeAction(string name, List<string> log, bool failOnUndo = false) : IUndoableAction
    {
        public string Description => name;
        public void Undo()
        {
            if (failOnUndo) throw new InvalidOperationException("boom");
            log.Add($"undo:{name}");
        }
        public void Redo() => log.Add($"redo:{name}");
    }

    [Fact]
    public void Constructor_RejectsZeroCapacity()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new UndoRedoManager(0));
    }

    [Fact]
    public void UndoThenRedo_CallsActionsInReverseOrder()
    {
        var log = new List<string>();
        var manager = new UndoRedoManager(10);
        manager.RecordExecuted(new FakeAction("a", log));
        manager.RecordExecuted(new FakeAction("b", log));

        manager.Undo();
        manager.Undo();
        manager.Redo();

        Assert.Equal(["undo:b", "undo:a", "redo:a"], log);
        Assert.Equal("a", manager.NextUndoDescription);
        Assert.Equal("b", manager.NextRedoDescription);
    }

    [Fact]
    public void RecordExecuted_ClearsRedo()
    {
        var log = new List<string>();
        var manager = new UndoRedoManager(10);
        manager.RecordExecuted(new FakeAction("a", log));
        manager.Undo();

        manager.RecordExecuted(new FakeAction("b", log));

        Assert.False(manager.CanRedo);
    }

    [Fact]
    public void Capacity_DropsOldestActions()
    {
        var log = new List<string>();
        var manager = new UndoRedoManager(2);
        manager.RecordExecuted(new FakeAction("a", log));
        manager.RecordExecuted(new FakeAction("b", log));
        manager.RecordExecuted(new FakeAction("c", log));

        manager.Undo();
        manager.Undo();

        Assert.False(manager.CanUndo);
        Assert.Equal(["undo:c", "undo:b"], log);
    }

    [Fact]
    public void FailedUndo_KeepsActionOnUndoStack()
    {
        var manager = new UndoRedoManager(10);
        manager.RecordExecuted(new FakeAction("a", [], failOnUndo: true));

        Assert.Throws<InvalidOperationException>(manager.Undo);

        Assert.True(manager.CanUndo);
        Assert.False(manager.CanRedo);
    }

    [Fact]
    public void StateChanged_IsRaisedOnRecord()
    {
        var manager = new UndoRedoManager(10);
        int raised = 0;
        manager.StateChanged += (_, _) => raised++;

        manager.RecordExecuted(new FakeAction("a", []));

        Assert.Equal(1, raised);
    }
}
