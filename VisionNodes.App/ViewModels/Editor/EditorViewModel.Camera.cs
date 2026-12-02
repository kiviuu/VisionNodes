using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Threading;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Nodes.IO;

namespace VisionNodes.App.ViewModels.Editor;

// Live camera preview: a new frame after every finished evaluation.
public partial class EditorViewModel
{
    /// <summary>At most ~30 frames per second: more is rarely what a camera delivers, and it only heats the CPU.</summary>
    private const int MinFrameMilliseconds = 33;

    /// <summary>How often the thumbnails and the profile follow a live camera (the preview follows every frame).</summary>
    private const int LiveDetailsMilliseconds = 250;

    private bool _liveFramePending;
    private long _lastLiveFrame;
    private long _lastLiveDetails;

    /// <summary>
    /// Called when an evaluation was DELIVERED: asks the live cameras for their next frame (and so the next
    /// evaluation) - at most every <see cref="MinFrameMilliseconds"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Why "after the previous result", not a timer that ticks every 33 ms: a new request cancels the running
    /// evaluation ("the latest request wins"). With a graph that needs 80 ms, a fixed 33 ms timer would cancel
    /// every evaluation before it finished - the preview would never change. Chaining frame -> result -> frame
    /// makes the frame rate follow the speed of the pipeline by itself: 30 fps for a light graph, fewer for a heavy
    /// one, and every frame shown is a finished result.
    /// </para>
    /// <para>
    /// A camera that failed (none connected, used by another application) is not asked again - that would retry
    /// opening it on every frame. Changing one of its parameters (e.g. Live off and on) tries again.
    /// </para>
    /// <para>
    /// Only one frame request is pending at a time (<see cref="_liveFramePending"/>): edits made while the camera
    /// runs also deliver evaluations, and each would otherwise start its own chain of frames.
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
        long wait = Math.Max(1, MinFrameMilliseconds - (Environment.TickCount64 - _lastLiveFrame));
        // RunOnce: a one-shot timer on the UI thread - the graph may only be touched there.
        DispatcherTimer.RunOnce(() =>
        {
            _liveFramePending = false;
            _lastLiveFrame = Environment.TickCount64;
            // Looked up again: in the meantime the node may have been deleted, switched off or bypassed.
            List<CameraNode> still = LiveCameras().Where(camera => cameras.Contains(camera.Id)).ToList();
            foreach (CameraNode camera in still)
            {
                camera.NextFrame();
            }
            if (still.Count > 0)
            {
                RequestLiveFrameRefresh();
            }
        }, TimeSpan.FromMilliseconds(wait));
    }

    /// <summary>Camera nodes (also inside groups) that want a new frame for every result.</summary>
    private IEnumerable<CameraNode> LiveCameras() =>
        AllNodes(_rootGraph).OfType<CameraNode>().Where(camera => camera.Live && !camera.IsBypassed);
}
