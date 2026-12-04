using System.Text.Json;

namespace VisionNodes.Core.Serialization;

/// <summary>
/// Backup copies of unsaved projects, for recovery after the app ended unexpectedly (a crash, a killed process,
/// a power cut). Each running app has a <see cref="AutosaveSession"/>; a backup whose session is no longer running
/// is "orphaned" - that is the work to offer back at the next start.
/// </summary>
/// <remarks>
/// <para>
/// Files per session, all in one folder: <c>&lt;id&gt;.vnproj</c> (the project), <c>&lt;id&gt;.json</c> (where it came
/// from and when) and <c>&lt;id&gt;.lock</c>. The session keeps its lock file OPEN with FileShare.None for as long
/// as it lives. The operating system closes the files of a process that ends in any way - a crash included - so
/// "can I open the lock file myself?" is a reliable "is that session still running?". No process ids, no
/// timestamps to guess with, and two app windows running at once never take each other's backups.
/// (On Linux / macOS .NET implements FileShare.None with an advisory flock, released the same way.)
/// </para>
/// <para>
/// The backup is a SEPARATE copy: the user's own project file is never written by the autosave - saving stays
/// a decision of the user.
/// </para>
/// </remarks>
public sealed class AutosaveStore(string folder)
{
    private const string ProjectExtension = ".vnproj";
    private const string InfoExtension = ".json";
    private const string LockExtension = ".lock";

    /// <summary>Where the backups are (created when the first session starts).</summary>
    public string Folder { get; } = folder;

    /// <summary>Starts the backups of this run of the app: a new id, its lock taken at once.</summary>
    /// <exception cref="IOException">The folder cannot be created or written.</exception>
    /// <exception cref="UnauthorizedAccessException">No permission to write the folder.</exception>
    public AutosaveSession StartSession()
    {
        Directory.CreateDirectory(Folder);
        string id = Guid.NewGuid().ToString("N");
        return new AutosaveSession(this, id, OpenLock(id));
    }

    /// <summary>
    /// Backups left by sessions that are no longer running, newest first. Each one holds its session's lock until
    /// it is deleted or disposed, so another app starting at the same moment cannot offer the same backup.
    /// </summary>
    /// <remarks>
    /// Never throws for a single bad entry: a broken info file or a backup that disappeared is skipped (and cleaned
    /// up when it is clearly garbage). Recovery is a convenience; it must not stop the app from starting.
    /// </remarks>
    public IReadOnlyList<AutosaveBackup> FindOrphaned()
    {
        if (!Directory.Exists(Folder))
        {
            return [];
        }

        var backups = new List<AutosaveBackup>();
        // GetFiles, not EnumerateFiles: the loop deletes files of this folder, so take the list first.
        foreach (string lockPath in Directory.GetFiles(Folder, "*" + LockExtension))
        {
            string id = Path.GetFileNameWithoutExtension(lockPath);
            FileStream? lockStream = TryOpenLock(id);
            if (lockStream is null)
            {
                continue; // that session is still running (or the file is not ours to touch)
            }

            AutosaveBackup? backup = TryReadBackup(id, lockStream);
            if (backup is null)
            {
                // A session that ended without leaving a usable backup (it never had unsaved changes, or it ended
                // while writing): nothing to offer, remove its files.
                DeleteFiles(id, lockStream);
            }
            else
            {
                backups.Add(backup);
            }
        }
        return backups.OrderByDescending(b => b.SavedAt).ToList();
    }

    internal string ProjectPath(string id) => Path.Combine(Folder, id + ProjectExtension);

    internal string InfoPath(string id) => Path.Combine(Folder, id + InfoExtension);

    private string LockPath(string id) => Path.Combine(Folder, id + LockExtension);

    private FileStream OpenLock(string id) =>
        new(LockPath(id), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

    private FileStream? TryOpenLock(string id)
    {
        try
        {
            return OpenLock(id);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private AutosaveBackup? TryReadBackup(string id, FileStream lockStream)
    {
        try
        {
            if (!File.Exists(ProjectPath(id)) || !File.Exists(InfoPath(id)))
            {
                return null;
            }
            AutosaveInfo? info = JsonSerializer.Deserialize<AutosaveInfo>(File.ReadAllText(InfoPath(id)));
            return info is null ? null : new AutosaveBackup(this, id, lockStream, info.OriginalPath, info.SavedAt);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>Removes a session's files; the lock last, after its stream is closed.</summary>
    internal void DeleteFiles(string id, FileStream lockStream)
    {
        TryDelete(ProjectPath(id));
        TryDelete(InfoPath(id));
        lockStream.Dispose();
        TryDelete(LockPath(id));
    }

    internal static void TryDelete(string path)
    {
        try
        {
            File.Delete(path); // no exception when the file does not exist
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A leftover file costs a few kB; it is cleaned up at a later start.
        }
    }

    /// <summary>What is stored next to a backup.</summary>
    internal sealed record AutosaveInfo(string? OriginalPath, DateTime SavedAt);
}

/// <summary>
/// The backups of one run of the app. Write the current project whenever it has unsaved changes, delete the backup
/// when there are none (saved, new, opened); <see cref="Dispose"/> at a normal exit removes everything.
/// </summary>
/// <remarks>
/// Thread-safety: writes and deletes are serialized by a semaphore, so a delete that comes while a write is still
/// running waits for it - the backup of an already saved project can never be written AFTER its deletion. All
/// awaits use ConfigureAwait(false): <see cref="Dispose"/> may wait on the UI thread for a running write, and that
/// write must not need the UI thread to finish.
/// </remarks>
public sealed class AutosaveSession : IDisposable
{
    private readonly AutosaveStore _store;
    private readonly string _id;
    private readonly FileStream _lock;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string? _lastJson;
    private string? _lastOriginalPath;
    private bool _disposed;

    internal AutosaveSession(AutosaveStore store, string id, FileStream lockStream)
    {
        _store = store;
        _id = id;
        _lock = lockStream;
    }

    /// <summary>A backup of this session is on disk.</summary>
    public bool HasBackup => _lastJson is not null;

    /// <summary>
    /// Writes <paramref name="document"/> as this session's backup - unless it is exactly what was written last
    /// time. The document should hold ABSOLUTE paths (captured without a project folder): the backup lives in
    /// another folder than the project, so relative paths would point nowhere.
    /// </summary>
    /// <param name="originalPath">The project file it belongs to; null for a project that was never saved.</param>
    /// <returns>True when a file was written.</returns>
    /// <exception cref="IOException">The backup cannot be written.</exception>
    public async Task<bool> WriteAsync(GraphDocument document, string? originalPath, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        // Serialized here, before waiting: the caller may change the editor right after this call returns its task.
        string json = JsonSerializer.Serialize(document, GraphJsonOptions.Instance);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (json == _lastJson && originalPath == _lastOriginalPath)
            {
                return false; // nothing changed since the last backup: do not touch the disk
            }

            // The project first, its info after: the info is what makes a backup "complete" (FindOrphaned skips a
            // backup without it), so a crash between the two never offers a half-written pair.
            await WriteAtomicallyAsync(_store.ProjectPath(_id), json, cancellationToken).ConfigureAwait(false);
            var info = new AutosaveStore.AutosaveInfo(originalPath, DateTime.UtcNow);
            await WriteAtomicallyAsync(_store.InfoPath(_id), JsonSerializer.Serialize(info), cancellationToken).ConfigureAwait(false);

            _lastJson = json;
            _lastOriginalPath = originalPath;
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Removes the backup (the project was saved, or replaced by a new / opened one). The session goes on.</summary>
    public async Task DeleteAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed || _lastJson is null)
            {
                return;
            }
            // The info first: without it the pair is no longer a backup, even if deleting the project fails.
            AutosaveStore.TryDelete(_store.InfoPath(_id));
            AutosaveStore.TryDelete(_store.ProjectPath(_id));
            _lastJson = null;
            _lastOriginalPath = null;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>A normal end of the app: the backup and the lock are removed - nothing to recover next time.</summary>
    public void Dispose()
    {
        _gate.Wait(); // a write still running finishes first (see remarks: it does not need this thread)
        try
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            _store.DeleteFiles(_id, _lock);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Temp file + rename, like <see cref="GraphDocumentFile.SaveAsync"/>: a crash mid-write keeps the old copy.</summary>
    private static async Task WriteAtomicallyAsync(string path, string content, CancellationToken cancellationToken)
    {
        string temporary = path + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temporary, content, cancellationToken).ConfigureAwait(false);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            AutosaveStore.TryDelete(temporary); // only still there if something above failed
        }
    }
}

/// <summary>
/// A backup left by a session that is no longer running. It holds that session's lock: <see cref="Delete"/> when
/// the user recovered or discarded it, <see cref="Dispose"/> to keep it for the next start.
/// </summary>
public sealed class AutosaveBackup : IDisposable
{
    private readonly AutosaveStore _store;
    private readonly string _id;
    private readonly FileStream _lock;

    internal AutosaveBackup(AutosaveStore store, string id, FileStream lockStream, string? originalPath, DateTime savedAt)
    {
        _store = store;
        _id = id;
        _lock = lockStream;
        OriginalPath = originalPath;
        SavedAt = savedAt;
    }

    /// <summary>The project file the backup belongs to; null for a project that was never saved.</summary>
    public string? OriginalPath { get; }

    /// <summary>When the backup was written (UTC).</summary>
    public DateTime SavedAt { get; }

    /// <summary>Reads the backed-up project (paths in it are absolute).</summary>
    /// <exception cref="InvalidDataException">The backup is damaged.</exception>
    public Task<GraphDocument> LoadAsync(CancellationToken cancellationToken = default) =>
        GraphDocumentFile.LoadAsync(_store.ProjectPath(_id), cancellationToken);

    /// <summary>Removes the backup for good (recovered or discarded).</summary>
    public void Delete() => _store.DeleteFiles(_id, _lock);

    /// <summary>Lets the backup go without deleting it: it is offered again at the next start.</summary>
    public void Dispose() => _lock.Dispose();
}
