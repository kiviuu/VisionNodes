using System.Diagnostics;
using OpenCvSharp;

namespace VisionNodes.Core.IO;

/// <summary>What a camera recording is doing, for the status bar.</summary>
/// <param name="Device">The camera (0 = the first).</param>
/// <param name="IsRecording">False once stopped (by the user, the camera, or an error).</param>
/// <param name="Frames">Frames in the file so far.</param>
/// <param name="Duration">How long the video plays so far.</param>
/// <param name="Error">Why the recording stopped on its own; null when it did not.</param>
public sealed record CameraRecordingStatus(int Device, string FilePath, bool IsRecording, int Frames, TimeSpan Duration, string? Error);

/// <summary>
/// Keeps a recording in REAL time: a video file has a fixed frame rate, a camera does not (a webcam that says 30 fps
/// may deliver 15 in a dim room, and a busy computer skips some). Every frame is written as often as the clock says
/// - twice when the camera was late, not at all when it was early - so a minute of recording plays for a minute.
/// </summary>
public sealed class FramePacer(double framesPerSecond)
{
    private long _written;

    /// <summary>
    /// How many times to write the frame that arrived <paramref name="elapsed"/> after the first one. At most a few
    /// seconds of copies at once: after a long stall (a laptop that slept) the video jumps instead of showing one
    /// picture for minutes.
    /// </summary>
    public int Due(TimeSpan elapsed)
    {
        long target = (long)Math.Floor(elapsed.TotalSeconds * framesPerSecond) + 1; // the first frame at 0 s is due once
        int due = (int)Math.Clamp(target - _written, 0, (long)Math.Ceiling(framesPerSecond * 5));
        _written = Math.Max(_written, target); // a capped stall is skipped, not caught up later
        return due;
    }
}

/// <summary>
/// One recording of a camera: the raw picture, every frame the camera delivers, into a video file. Driven by the
/// camera's reader thread (<see cref="CameraFeed"/>); stopped from any thread - the feed serializes both.
/// </summary>
internal sealed class CameraRecording(int device, string filePath, VideoFormat format)
{
    private readonly Stopwatch _clock = new();
    private VideoFileWriter? _writer;
    private FramePacer? _pacer;

    public bool IsActive { get; private set; } = true;

    public CameraRecordingStatus Status => new(device, filePath, IsActive, _writer?.FrameCount ?? 0,
        _writer is { } w ? TimeSpan.FromSeconds(w.FrameCount / w.FramesPerSecond) : TimeSpan.Zero, Error);

    private string? Error { get; set; }

    /// <summary>A frame from the camera; the writer starts with the first one (its size is the video's).</summary>
    public void Add(Mat frame, double framesPerSecond)
    {
        if (!IsActive)
        {
            return;
        }
        try
        {
            if (_writer is null)
            {
                _writer = new VideoFileWriter(filePath, format, framesPerSecond);
                _pacer = new FramePacer(framesPerSecond);
                _clock.Start();
            }
            for (int copies = _pacer!.Due(_clock.Elapsed); copies > 0; copies--)
            {
                _writer.Write(frame);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OpenCVException)
        {
            // The disk is full, the codec refused... The camera goes on; only the recording ends, and says why.
            Stop(ex.Message);
        }
    }

    /// <summary>Ends the recording and finishes the file (it plays only after this).</summary>
    public void Stop(string? error = null)
    {
        if (!IsActive)
        {
            return;
        }
        IsActive = false;
        Error ??= error;
        _writer?.Dispose();
        if (_writer is null)
        {
            Error ??= "The camera delivered no picture: nothing was recorded.";
        }
    }
}
