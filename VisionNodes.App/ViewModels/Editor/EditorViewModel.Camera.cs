using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Avalonia.Threading;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Nodes.IO;

namespace VisionNodes.App.ViewModels.Editor;

// Live camera preview: a new frame after every finished evaluation, at most at each camera's Frame rate.
public partial class EditorViewModel
{
    /// <summary>How often the thumbnails and the profile follow a live camera (the preview follows every frame).</summary>
    private const int LiveDetailsMilliseconds = 250;

    /// <summary>
    /// Cameras whose next frame is due within this much of the earliest one take it in the same step: two cameras at
    /// 20 fps should not cost two evaluations per frame because their timers are a millisecond apart.
    /// </summary>
    private static readonly TimeSpan SameFrameTolerance = TimeSpan.FromMilliseconds(5);

    private bool _liveFramePending;
    private long _lastLiveDetails;

    /// <summary>When each camera last took a frame (Stopwatch timestamps): every camera has its own Frame rate.</summary>
    private readonly Dictionary<Guid, long> _lastCameraFrame = new();

    /// <summary>
    /// Called when an evaluation was DELIVERED: asks the live cameras for their next frame (and so the next
    /// evaluation) - each at most <see cref="CameraNode.FrameRate"/> times a second.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Why "after the previous result", not a timer that ticks every 50 ms: a new request cancels the running
    /// evaluation ("the latest request wins"). With a graph that needs 80 ms, a fixed 50 ms timer would cancel
    /// every evaluation before it finished - the preview would never change. Chaining frame -> result -> frame
    /// makes the frame rate follow the speed of the pipeline by itself: the camera's Frame rate for a light graph,
    /// fewer for a heavy one, and every frame shown is a finished result. A lower Frame rate leaves the UI thread
    /// time between the frames - what keeps the editor responsive with a heavy graph.
    /// </para>
    /// <para>
    /// A camera that failed (none connected, used by another application) is not asked again - that would retry
    /// opening it on every frame. Changing one of its parameters (e.g. Live off and on) tries again. Neither is a
    /// camera with Frame rate 0: it keeps its picture; a change of the rate computes it again and restarts the chain.
    /// </para>
    /// <para>
    /// Only one frame request is pending at a time (<see cref="_liveFramePending"/>): edits made while the camera
    /// runs also deliver evaluations, and each would otherwise start its own chain of frames.
    /// </para>
    /// <para>
    /// Stopwatch, not Environment.TickCount64: TickCount64 moves in steps of ~15 ms on Windows - a third of the
    /// 50 ms between two frames at 20 fps.
    /// </para>
    /// </remarks>
    private void ScheduleLiveFrame(EvaluationReport report)
    {
        if (_liveFramePending)
        {
            return;
        }
        List<Guid> cameras = LiveCameras()
            .Where(camera => report.GetOutcome(camera.Id)?.Status != NodeStatus.Failed)
            .Select(camera => camera.Id)
            .ToList();
        if (cameras.Count == 0)
        {
            return;
        }

        _liveFramePending = true;
        TimeSpan wait = LiveCameras().Where(camera => cameras.Contains(camera.Id)).Min(TimeToNextFrame);
        // RunOnce: a one-shot timer on the UI thread - the graph may only be touched there.
        DispatcherTimer.RunOnce(() =>
        {
            _liveFramePending = false;
            // Looked up again: in the meantime the node may have been deleted, switched off, bypassed or slowed down.
            List<CameraNode> still = LiveCameras().Where(camera => cameras.Contains(camera.Id)).ToList();
            if (still.Count == 0)
            {
                return;
            }
            // The earliest camera is due now (the timer waited for it); the others only if their frame is due too.
            TimeSpan earliest = still.Min(TimeToNextFrame);
            long now = Stopwatch.GetTimestamp();
            foreach (CameraNode camera in still.Where(camera => TimeToNextFrame(camera) <= earliest + SameFrameTolerance))
            {
                _lastCameraFrame[camera.Id] = now;
                camera.NextFrame();
            }
            RequestLiveFrameRefresh();
        }, wait > TimeSpan.FromMilliseconds(1) ? wait : TimeSpan.FromMilliseconds(1));
    }

    /// <summary>How long until <paramref name="camera"/> may take its next frame (zero or less: now).</summary>
    private TimeSpan TimeToNextFrame(CameraNode camera)
    {
        var interval = TimeSpan.FromSeconds(1.0 / camera.FrameRate); // FrameRate > 0: see LiveCameras
        return _lastCameraFrame.TryGetValue(camera.Id, out long last)
            ? interval - Stopwatch.GetElapsedTime(last)
            : TimeSpan.Zero;
    }

    /// <summary>Camera nodes (also inside groups) that want a new frame for every result.</summary>
    private IEnumerable<CameraNode> LiveCameras() =>
        AllNodes(_rootGraph).OfType<CameraNode>().Where(camera => camera.Live && camera.FrameRate > 0 && !camera.IsBypassed);
}
