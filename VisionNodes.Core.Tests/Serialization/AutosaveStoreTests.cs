using System.Text.Json;
using VisionNodes.Core.Serialization;

namespace VisionNodes.Core.Tests.Serialization;

public sealed class AutosaveStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "VisionNodes.Tests", "autosave " + Guid.NewGuid().ToString("N"));

    private string Live => Path.Combine(_root, "live");

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private static GraphDocument Document(double x = 10) => new()
    {
        Nodes =
        [
            new NodeDocument { Id = Guid.NewGuid(), TypeId = "io.load-image", X = x, Y = 20,
                State = JsonSerializer.SerializeToElement(new { path = @"C:\data\a.png" }) }
        ]
    };

    /// <summary>
    /// What a crash leaves behind: the session's files with a lock file nobody holds any more. A running session's
    /// lock cannot be copied (FileShare.None), so its files are copied and an empty, free lock file is created.
    /// </summary>
    private string SimulateCrash(string from)
    {
        string crashed = Path.Combine(_root, "crashed");
        Directory.CreateDirectory(crashed);
        foreach (string file in Directory.GetFiles(from).Where(f => !f.EndsWith(".lock", StringComparison.Ordinal)))
        {
            File.Copy(file, Path.Combine(crashed, Path.GetFileName(file)));
            File.WriteAllText(Path.Combine(crashed, Path.GetFileNameWithoutExtension(file) + ".lock"), "");
        }
        return crashed;
    }

    [Fact]
    public async Task ARunningSessionsBackupIsNotOrphaned()
    {
        var store = new AutosaveStore(Live);
        using AutosaveSession session = store.StartSession();
        Assert.True(await session.WriteAsync(Document(), @"C:\projects\cells.vnproj"));

        // Another app started now (a second window) must not take the backup of a session that is still running.
        Assert.Empty(new AutosaveStore(Live).FindOrphaned());
    }

    [Fact]
    public async Task ABackupLeftByACrashIsFoundAndLoads()
    {
        var store = new AutosaveStore(Live);
        using AutosaveSession session = store.StartSession();
        GraphDocument written = Document(x: 123);
        DateTime before = DateTime.UtcNow;
        await session.WriteAsync(written, @"C:\projects\cells.vnproj");

        IReadOnlyList<AutosaveBackup> found = new AutosaveStore(SimulateCrash(Live)).FindOrphaned();

        AutosaveBackup backup = Assert.Single(found);
        using (backup)
        {
            Assert.Equal(@"C:\projects\cells.vnproj", backup.OriginalPath);
            Assert.InRange(backup.SavedAt, before.AddSeconds(-1), DateTime.UtcNow.AddSeconds(1));
            GraphDocument loaded = await backup.LoadAsync();
            Assert.Equal(123, Assert.Single(loaded.Nodes).X);
        }
    }

    [Fact]
    public async Task AnUntitledProjectKeepsANullOriginalPath()
    {
        using AutosaveSession session = new AutosaveStore(Live).StartSession();
        await session.WriteAsync(Document(), originalPath: null);

        using AutosaveBackup backup = Assert.Single(new AutosaveStore(SimulateCrash(Live)).FindOrphaned());
        Assert.Null(backup.OriginalPath);
    }

    [Fact]
    public async Task TheSameDocumentIsNotWrittenTwice()
    {
        using AutosaveSession session = new AutosaveStore(Live).StartSession();
        GraphDocument document = Document();

        Assert.True(await session.WriteAsync(document, null));
        Assert.False(await session.WriteAsync(document, null));          // nothing changed: the disk is not touched
        Assert.True(await session.WriteAsync(document, @"C:\p.vnproj"));  // saved as: the info changes
        Assert.True(await session.WriteAsync(Document(x: 99), @"C:\p.vnproj"));
    }

    [Fact]
    public async Task DeleteRemovesTheBackupButKeepsTheSessionGoing()
    {
        var store = new AutosaveStore(Live);
        using AutosaveSession session = store.StartSession();
        GraphDocument document = Document();
        await session.WriteAsync(document, null);

        await session.DeleteAsync(); // e.g. the project was saved

        Assert.False(session.HasBackup);
        Assert.Empty(Directory.GetFiles(Live, "*.vnproj"));
        Assert.Empty(new AutosaveStore(SimulateCrash(Live)).FindOrphaned());
        // The same document again after a delete IS written (the "unchanged" memory was cleared with the file).
        Assert.True(await session.WriteAsync(document, null));
    }

    [Fact]
    public async Task ANormalEndLeavesNothingBehind()
    {
        var store = new AutosaveStore(Live);
        AutosaveSession session = store.StartSession();
        await session.WriteAsync(Document(), null);

        session.Dispose();

        Assert.Empty(Directory.GetFiles(Live));
        Assert.Empty(store.FindOrphaned());
    }

    [Fact]
    public async Task DeletingARecoveredBackupRemovesItsFilesAndDisposingKeepsIt()
    {
        using AutosaveSession first = new AutosaveStore(Live).StartSession();
        await first.WriteAsync(Document(), null);
        var crashed = new AutosaveStore(SimulateCrash(Live));

        // "Later": let it go - it is offered again at the next start.
        Assert.Single(crashed.FindOrphaned()).Dispose();
        AutosaveBackup again = Assert.Single(crashed.FindOrphaned());

        // "Recover" / "Discard": gone for good.
        again.Delete();
        Assert.Empty(crashed.FindOrphaned());
        Assert.Empty(Directory.GetFiles(crashed.Folder));
    }

    [Fact]
    public void AFoundBackupCannotBeOfferedTwiceAtTheSameTime()
    {
        string crashed = Path.Combine(_root, "crashed");
        Directory.CreateDirectory(crashed);
        string id = Guid.NewGuid().ToString("N");
        File.WriteAllText(Path.Combine(crashed, id + ".vnproj"), JsonSerializer.Serialize(Document(), GraphJsonOptions.Instance));
        File.WriteAllText(Path.Combine(crashed, id + ".json"), """{"OriginalPath":null,"SavedAt":"2026-12-04T10:00:00Z"}""");
        File.WriteAllText(Path.Combine(crashed, id + ".lock"), "");

        // Two apps started at the same moment: the first one holds the lock, the second does not see the backup.
        using AutosaveBackup taken = Assert.Single(new AutosaveStore(crashed).FindOrphaned());
        Assert.Empty(new AutosaveStore(crashed).FindOrphaned());
    }

    [Fact]
    public void IncompleteOrBrokenLeftoversAreCleanedUpWithoutAnError()
    {
        string crashed = Path.Combine(_root, "crashed");
        Directory.CreateDirectory(crashed);
        // A session that never had unsaved changes: only its lock.
        File.WriteAllText(Path.Combine(crashed, "a.lock"), "");
        // A crash between writing the project and its info: no info = not a backup.
        File.WriteAllText(Path.Combine(crashed, "b.lock"), "");
        File.WriteAllText(Path.Combine(crashed, "b.vnproj"), "{}");
        // A damaged info file.
        File.WriteAllText(Path.Combine(crashed, "c.lock"), "");
        File.WriteAllText(Path.Combine(crashed, "c.vnproj"), "{}");
        File.WriteAllText(Path.Combine(crashed, "c.json"), "not json");

        Assert.Empty(new AutosaveStore(crashed).FindOrphaned());
        Assert.Empty(Directory.GetFiles(crashed));
    }

    [Fact]
    public void NoFolderMeansNoBackups() =>
        Assert.Empty(new AutosaveStore(Path.Combine(_root, "never created")).FindOrphaned());
}
