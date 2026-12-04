using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenCvSharp;
using VisionNodes.App.Services;
using VisionNodes.Core.IO;
using VisionNodes.Core.Nodes.IO;

namespace VisionNodes.App.ViewModels.Editor;

// Recording a camera into a video: started from the Camera node's menu, shown and stopped in the status bar.
public partial class EditorViewModel
{
    /// <summary>How often the status bar's recording time is refreshed.</summary>
    private static readonly TimeSpan RecordingRefresh = TimeSpan.FromMilliseconds(500);

    private DispatcherTimer? _recordingTimer;

    /// <summary>The recordings the status bar shows (by file): to notice when one ended on its own.</summary>
    private readonly HashSet<string> _shownRecordings = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A camera records: the status bar shows it with a Stop button.</summary>
    [ObservableProperty]
    public partial bool IsRecording { get; private set; }

    /// <summary>"Camera 0: 00:12 -> clip.mp4" (several cameras: one after the other).</summary>
    [ObservableProperty]
    public partial string RecordingText { get; private set; } = "";

    /// <summary>
    /// The node menu's "Record to video...": asks for the file (its extension chooses the format), then records the
    /// camera's raw picture - every frame it delivers, in real time - until Stop. The recording does not depend on the
    /// graph: it goes on while the graph is edited, also when the node is deleted (the status bar keeps its Stop).
    /// </summary>
    [RelayCommand]
    private async Task RecordContextCameraAsync()
    {
        if (SelectedNode?.Node is not CameraNode camera)
        {
            return;
        }
        string? path = await _dialogs.SaveVideoAsync($"camera {camera.Device} {DateTime.Now:yyyy-MM-dd HH-mm-ss}.mp4");
        if (path is null)
        {
            return;
        }
        // A name typed without one of the three extensions: MP4, the default (the dialog's types are only a suggestion
        // on some systems).
        if (VideoFormats.FromPath(path) is not { } format)
        {
            format = VideoFormat.Mp4;
            path += VideoFormats.Extension(format);
        }
        try
        {
            // The node's own resolution: the same feed as its live preview (another size would restart the camera).
            CameraFeeds.StartRecording(camera.Device, new Size(camera.Width, camera.Height), path, format);
            StatusText = $"Recording camera {camera.Device} into {Path.GetFileName(path)}. Stop it in the status bar.";
            _shownRecordings.Add(path);
            RefreshRecordings();
            _recordingTimer ??= CreateRecordingTimer();
            _recordingTimer.Start();
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            StatusText = $"Cannot record camera {camera.Device}: {ex.Message}";
            AppLog.Warning($"Recording camera {camera.Device} into {path} failed", ex);
        }
    }

    /// <summary>The status bar's Stop: ends every running recording and finishes the files.</summary>
    [RelayCommand]
    private void StopRecording()
    {
        var saved = new List<string>();
        foreach (CameraRecordingStatus running in CameraFeeds.Recordings().Where(r => r.IsRecording))
        {
            if (CameraFeeds.StopRecording(running.Device) is { } done)
            {
                _shownRecordings.Remove(done.FilePath);
                saved.Add(Describe(done));
            }
        }
        RefreshRecordings();
        if (saved.Count > 0)
        {
            StatusText = string.Join(" ", saved);
        }
    }

    private DispatcherTimer CreateRecordingTimer()
    {
        // DispatcherTimer: ticks on the UI thread, where the bound properties may be set.
        var timer = new DispatcherTimer { Interval = RecordingRefresh };
        timer.Tick += (_, _) => RefreshRecordings();
        return timer;
    }

    /// <summary>
    /// Reads the recordings' state into the status bar. A recording that ended ON ITS OWN (camera unplugged, disk full)
    /// is reported once in the status text - otherwise the red dot would just disappear without a word.
    /// </summary>
    private void RefreshRecordings()
    {
        IReadOnlyList<CameraRecordingStatus> all = CameraFeeds.Recordings();
        List<CameraRecordingStatus> running = all.Where(r => r.IsRecording).ToList();
        foreach (CameraRecordingStatus ended in all.Where(r => !r.IsRecording && _shownRecordings.Remove(r.FilePath)))
        {
            StatusText = Describe(ended);
        }

        IsRecording = running.Count > 0;
        RecordingText = string.Join("   ", running.Select(r =>
            $"Camera {r.Device}: {r.Duration:mm\\:ss} -> {Path.GetFileName(r.FilePath)}"));
        if (!IsRecording)
        {
            _recordingTimer?.Stop(); // nothing to follow: no ticks while nobody records
        }
    }

    private static string Describe(CameraRecordingStatus recording) =>
        recording.Error is null
            ? $"Saved the recording of camera {recording.Device}: {recording.FilePath} ({recording.Duration:mm\\:ss}, {recording.Frames} frames)."
            : $"The recording of camera {recording.Device} stopped: {recording.Error} " +
              (recording.Frames > 0 ? $"Saved {recording.FilePath} ({recording.Duration:mm\\:ss})." : "");
}
