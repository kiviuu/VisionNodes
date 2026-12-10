using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using Avalonia.Threading;
using VisionNodes.App.ViewModels;
using VisionNodes.App.ViewModels.Editor;
using VisionNodes.Core.Serialization;

namespace VisionNodes.App.Services;

/// <summary>
/// Autosave: while the project has unsaved changes, a backup copy of it is written every <see cref="Interval"/>
/// (Tools > Settings; half a minute by default), in the user's settings folder - never over the project file. When there is nothing unsaved any more - saved,
/// new or opened project, or undone back to the saved state - the backup is deleted; at a normal exit too. So a
/// backup that survives to the next start means the app did not end normally, and the start offers it back
/// (<see cref="MainViewModel.OfferRecoveryAsync"/>).
/// </summary>
/// <remarks>
/// <para>
/// Why a timer and not "after every edit"? The history already records every edit; writing a file for each
/// slider step would just wear the disk. Half a minute is the usual trade-off: at most that much work is lost.
/// A tick with nothing new (the same document as last time) writes nothing - <see cref="AutosaveSession"/> compares.
/// </para>
/// <para>
/// Threads: the DispatcherTimer ticks on the UI thread, which is where the editor may be read (CaptureDocument).
/// Only the file writing runs off it (async I/O inside the session).
/// </para>
/// </remarks>
public sealed class AutosaveService : IDisposable
{
    private readonly MainViewModel _main;
    private readonly AutosaveStore _store;
    private readonly AutosaveSession _session;
    private readonly DispatcherTimer _timer;
    private bool _writing;
    private bool _failing;

    private AutosaveService(MainViewModel main, AutosaveStore store, AutosaveSession session, TimeSpan interval)
    {
        _main = main;
        _store = store;
        _session = session;
        _main.Editor.PropertyChanged += OnEditorPropertyChanged;
        _timer = new DispatcherTimer { Interval = interval };
        _timer.Tick += OnTick;
        _timer.Start();
    }

    /// <summary>
    /// Starts the autosave of this run of the app; null (and a line in the log) when the backup folder cannot be
    /// used - the app then simply works without it.
    /// </summary>
    public static AutosaveService? TryStart(MainViewModel main, string folder, TimeSpan interval)
    {
        var store = new AutosaveStore(folder);
        try
        {
            return new AutosaveService(main, store, store.StartSession(), interval);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warning($"Autosave is off: the folder {folder} cannot be used", ex);
            return null;
        }
    }

    /// <summary>How often a backup is written (Tools > Settings changes it while the app runs; the next tick follows it).</summary>
    public TimeSpan Interval
    {
        get => _timer.Interval;
        set => _timer.Interval = value;
    }

    /// <summary>The backups that earlier runs of the app left behind (see <see cref="AutosaveStore.FindOrphaned"/>).</summary>
    public IReadOnlyList<AutosaveBackup> FindOrphaned() => _store.FindOrphaned();

    /// <summary>The app ends normally: the timer stops and the backup is deleted.</summary>
    public void Dispose()
    {
        _timer.Stop();
        _main.Editor.PropertyChanged -= OnEditorPropertyChanged;
        _session.Dispose();
    }

    /// <summary>"async void": an event handler (the timer's Tick), so nothing may escape it - see the catch.</summary>
    private async void OnTick(object? sender, EventArgs e)
    {
        // A write still running (slow disk): skip this tick rather than queueing writes behind each other.
        if (_writing || !_main.Editor.IsDirty)
        {
            return;
        }
        _writing = true;
        try
        {
            // Absolute paths: the backup lives in another folder than the project (see AutosaveSession.WriteAsync).
            GraphDocument document = _main.Editor.CaptureDocument(projectDirectory: null);
            await _session.WriteAsync(document, _main.ProjectPath);
            _failing = false;
        }
        catch (Exception ex)
        {
            // Everything, on purpose: autosave is a safety net running in the background - a problem with it must
            // never take down the session it is there to protect. Logged once per streak of failures, not every tick.
            if (!_failing)
            {
                AppLog.Error("Autosave failed", ex);
                _failing = true;
            }
        }
        finally
        {
            _writing = false;
        }
    }

    /// <summary>Nothing unsaved any more (saved, new, opened, undone to the saved state): the backup goes.</summary>
    private void OnEditorPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(EditorViewModel.IsDirty) && !_main.Editor.IsDirty)
        {
            // Not awaited: DeleteAsync never throws for a file it cannot delete, and it waits for a running write
            // itself, so the order "write, then delete" holds without the UI thread waiting. No "is there a backup?"
            // check here: a write that started just before the save is not finished yet - DeleteAsync looks only
            // after it (and does nothing when there is no backup).
            _ = _session.DeleteAsync();
        }
    }
}
