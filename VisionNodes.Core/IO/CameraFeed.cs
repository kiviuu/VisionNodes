using OpenCvSharp;
using VisionNodes.Core.Algorithms;

namespace VisionNodes.Core.IO;

/// <summary>A camera picture: the frame and - with background subtraction on - its moving objects and the background.</summary>
/// <remarks>The caller owns all three Mats.</remarks>
public sealed record CameraPicture(Mat Image, Mat? Moving, Mat? Background) : IDisposable
{
    public void Dispose()
    {
        Image.Dispose();
        Moving?.Dispose();
        Background?.Dispose();
    }
}

/// <summary>
/// Keeps a video source (a camera) open and always holds its NEWEST frame, read on its own thread.
/// </summary>
/// <remarks>
/// <para>
/// Why a thread that reads all the time, instead of reading one frame when the graph asks for it: a camera
/// driver queues the frames it captures (often 4-5 of them). Reading only "when needed" would return the OLDEST
/// queued frame - the preview would lag behind reality by a fraction of a second, more with a slow graph. The
/// reader empties the queue continuously and keeps only the last frame, so the graph always gets the newest one.
/// </para>
/// <para>
/// A dedicated <see cref="Thread"/>, not a Task: VideoCapture.Read BLOCKS until the next frame (33 ms at 30 fps),
/// forever. A thread-pool thread blocked like that for the whole session would be taken from everybody else.
/// </para>
/// <para>
/// The feed stops by itself when nobody asked for a frame for <see cref="IdleTimeout"/>: the camera's light goes
/// off when the editor no longer shows it live, without the UI having to remember to close anything.
/// </para>
/// <para>
/// Background subtraction (Camera node's Background) also runs on this thread: its model learns from every frame in
/// order, and this thread is the one that sees them all - at the camera's rate, whatever the graph's speed. The
/// settings come with the request; when they change, the model starts over. One model per camera: two Camera nodes
/// of the same camera with different settings would keep restarting it (the last request wins).
/// </para>
/// </remarks>
public sealed class CameraFeed : IDisposable
{
    /// <summary>How many failed reads in a row mean "the camera is gone" (unplugged, taken by another app).</summary>
    private const int MaxFailedReads = 50;

    private readonly Func<VideoCapture> _open;
    private readonly Thread _thread;
    private readonly object _gate = new();

    // Guarded by _gate.
    private Mat? _latest;
    private Mat? _latestMoving, _latestBackground;
    private BackgroundSettings? _latestSettings; // the model that computed _latestMoving (null: none)
    private BackgroundSettings? _wantedSettings; // what the last request asked for
    private long _frameNumber;
    private string? _error;
    private bool _stopped;

    private volatile bool _stopRequested;
    private long _lastUsed = Environment.TickCount64;

    // The recording (if any): written by the reader thread, started / stopped from others. A lock of its own, so
    // encoding a frame never makes GetFrame wait.
    private readonly object _recordGate = new();
    private CameraRecording? _recording;
    private double _framesPerSecond = DefaultFramesPerSecond;

    /// <summary>A recording's frame rate when the camera does not tell its own.</summary>
    private const double DefaultFramesPerSecond = 30;

    /// <param name="open">Opens the source; called on the feed's thread (opening a camera can take a second).</param>
    public CameraFeed(Func<VideoCapture> open, TimeSpan idleTimeout)
    {
        _open = open;
        IdleTimeout = idleTimeout;
        _thread = new Thread(ReadLoop) { IsBackground = true, Name = "VisionNodes camera" };
        _thread.Start();
    }

    public TimeSpan IdleTimeout { get; }

    /// <summary>False once the reader has ended: idle, disposed, or the source failed.</summary>
    public bool IsRunning
    {
        get
        {
            lock (_gate)
            {
                return !_stopped;
            }
        }
    }

    /// <summary>
    /// A COPY of the newest frame (the caller owns it). Waits for the first frame after the start. A feed whose
    /// source has ended still gives its last frame; one that never delivered a frame reports why.
    /// </summary>
    /// <exception cref="InvalidOperationException">No frame: the source cannot be opened or read, or the wait timed out.</exception>
    public Mat GetFrame(TimeSpan timeout, CancellationToken cancellationToken)
    {
        // Without a model there is only the image: handed over as it is (the picture's own copy).
        return GetPicture(timeout, null, cancellationToken).Image;
    }

    /// <summary>
    /// Like <see cref="GetFrame"/>, with the moving objects and the background of <paramref name="background"/>'s
    /// model (null or off: none). A new setting (re)starts the model and waits for its first frame.
    /// </summary>
    /// <exception cref="InvalidOperationException">No frame: the source cannot be opened or read, or the wait timed out.</exception>
    public CameraPicture GetPicture(TimeSpan timeout, BackgroundSettings? background, CancellationToken cancellationToken)
    {
        Interlocked.Exchange(ref _lastUsed, Environment.TickCount64);
        long deadline = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
        BackgroundSettings? wanted = background is { IsOn: true } ? background : null;
        lock (_gate)
        {
            _wantedSettings = wanted;
            // With a model: wait for a frame that model has seen. A source that ended gives its last frame as it is.
            while (_latest is null || (wanted is not null && _latestSettings != wanted && !_stopped))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_stopped)
                {
                    throw new InvalidOperationException(_error ?? "The camera stopped before it delivered a picture.");
                }
                long left = deadline - Environment.TickCount64;
                if (left <= 0)
                {
                    throw new InvalidOperationException("The camera delivered no picture in time.");
                }
                // Monitor.Wait releases the lock while waiting; the reader's PulseAll wakes us. Short slices, so a
                // cancellation is noticed quickly too.
                Monitor.Wait(_gate, (int)Math.Min(left, 100));
            }
            bool withModel = wanted is not null && _latestSettings == wanted;
            return new CameraPicture(_latest.Clone(),
                withModel ? _latestMoving?.Clone() : null, withModel ? _latestBackground?.Clone() : null);
        }
    }

    /// <summary>How many frames were read so far (a new number = a new picture).</summary>
    public long FrameNumber
    {
        get
        {
            lock (_gate)
            {
                return _frameNumber;
            }
        }
    }

    /// <summary>The recording's state; null when this feed never recorded.</summary>
    public CameraRecordingStatus? Recording
    {
        get
        {
            lock (_recordGate)
            {
                return _recording?.Status;
            }
        }
    }

    public bool IsRecording
    {
        get
        {
            lock (_recordGate)
            {
                return _recording is { IsActive: true };
            }
        }
    }

    /// <summary>
    /// Starts writing every frame the camera delivers into <paramref name="filePath"/>, in real time (see
    /// <see cref="FramePacer"/>). The feed keeps running while it records, also when nobody shows the camera.
    /// </summary>
    /// <exception cref="InvalidOperationException">Already recording, or the feed has stopped.</exception>
    public void StartRecording(int device, string filePath, VideoFormat format)
    {
        lock (_recordGate)
        {
            if (_recording is { IsActive: true })
            {
                throw new InvalidOperationException($"Camera {device} is already recording.");
            }
            if (!IsRunning)
            {
                throw new InvalidOperationException($"Camera {device} is not running.");
            }
            _recording = new CameraRecording(device, filePath, format);
        }
    }

    /// <summary>Stops the recording and finishes its file; the state after it (null when there was none).</summary>
    public CameraRecordingStatus? StopRecording(string? error = null)
    {
        lock (_recordGate)
        {
            _recording?.Stop(error);
            return _recording?.Status;
        }
    }

    /// <summary>On the reader thread, with the frame still its own (before it becomes the shared latest one).</summary>
    private void Record(Mat frame)
    {
        lock (_recordGate)
        {
            _recording?.Add(frame, _framesPerSecond);
        }
    }

    private void ReadLoop()
    {
        VideoCapture? capture = null;
        Mat buffer = new();
        BackgroundModel? model = null;
        string? recordingEnd = null;
        try
        {
            capture = _open();
            if (!capture.IsOpened())
            {
                Stop("The camera cannot be opened: is it connected, and not used by another application?");
                return;
            }
            // What the driver says; webcams often say 30 whatever they deliver - the pacer keeps the real time anyway.
            double fps = capture.Fps;
            _framesPerSecond = double.IsFinite(fps) && fps is > 0 and <= 240 ? fps : DefaultFramesPerSecond;
            int failed = 0;
            while (!_stopRequested)
            {
                if (Environment.TickCount64 - Interlocked.Read(ref _lastUsed) > IdleTimeout.TotalMilliseconds && !IsRecording)
                {
                    break; // nobody watches and nothing records: free the camera
                }
                if (!capture.Read(buffer) || buffer.Empty())
                {
                    if (++failed >= MaxFailedReads)
                    {
                        recordingEnd = "The camera stopped delivering pictures (unplugged, or taken by another application?).";
                        Stop(recordingEnd);
                        return;
                    }
                    Thread.Sleep(10);
                    continue;
                }
                failed = 0;
                Record(buffer);
                // The background model, outside the lock (it takes a few milliseconds): restarted when the wanted
                // settings changed, dropped when nobody wants it any more.
                BackgroundSettings? wanted;
                lock (_gate)
                {
                    wanted = _wantedSettings;
                }
                if (model is not null && model.Settings != wanted)
                {
                    model.Dispose();
                    model = null;
                }
                if (model is null && wanted is not null)
                {
                    model = new BackgroundModel(wanted);
                }
                Mat? moving = model?.Apply(buffer);
                Mat? background = model?.Background();
                lock (_gate)
                {
                    if (_stopRequested)
                    {
                        moving?.Dispose();
                        background?.Dispose();
                        break; // Dispose already freed the latest frame: do not put a new one there
                    }
                    // Swap instead of copy: the new frame becomes the latest, the old one the next read buffer.
                    (_latest, buffer) = (buffer, _latest ?? new Mat());
                    _latestMoving?.Dispose();
                    _latestBackground?.Dispose();
                    (_latestMoving, _latestBackground, _latestSettings) = (moving, background, model?.Settings);
                    _frameNumber++;
                    Monitor.PulseAll(_gate);
                }
            }
            Stop(null);
        }
        catch (Exception ex)
        {
            recordingEnd = $"The camera failed: {ex.Message}";
            Stop(recordingEnd);
        }
        finally
        {
            StopRecording(recordingEnd); // the file is finished whatever ended the feed
            capture?.Dispose(); // releases the device (the camera's light goes off)
            buffer.Dispose();
            model?.Dispose();
        }
    }

    private void Stop(string? error)
    {
        lock (_gate)
        {
            _error ??= error;
            _stopped = true;
            Monitor.PulseAll(_gate); // waiting callers get the error at once, not after their timeout
        }
    }

    /// <summary>Stops the reader and waits for it (at most a few seconds: a driver can be slow to let go).</summary>
    public void Dispose()
    {
        _stopRequested = true;
        if (Thread.CurrentThread != _thread)
        {
            _thread.Join(TimeSpan.FromSeconds(3));
        }
        lock (_gate)
        {
            _latest?.Dispose();
            _latest = null;
            _latestMoving?.Dispose();
            _latestBackground?.Dispose();
            (_latestMoving, _latestBackground, _latestSettings) = (null, null, null);
            _stopped = true;
        }
    }
}

/// <summary>
/// The open cameras of the process, one feed per device: a camera can be opened only once, and several Camera
/// nodes (or a group's inner graph) may show the same one.
/// </summary>
public static class CameraFeeds
{
    /// <summary>Opening a camera (driver start, exposure settling) can take a few seconds the first time.</summary>
    private static readonly TimeSpan OpenTimeout = TimeSpan.FromSeconds(10);

    private static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(3);

    private static readonly object Gate = new();
    private static readonly Dictionary<int, (CameraFeed Feed, Size Requested)> Feeds = new();

    /// <summary>A copy of the newest frame of camera <paramref name="device"/> (0 = the first camera).</summary>
    /// <param name="requested">Wished resolution; 0 x 0 = the camera's default. The camera may pick the nearest it supports.</param>
    /// <exception cref="InvalidOperationException">The camera cannot be opened or delivers nothing.</exception>
    public static Mat GetFrame(int device, Size requested, CancellationToken cancellationToken)
    {
        return GetPicture(device, requested, null, cancellationToken).Image; // no model: the image is all there is
    }

    /// <summary>The newest picture of the camera, with the moving objects of <paramref name="background"/>'s model.</summary>
    /// <exception cref="InvalidOperationException">The camera cannot be opened or delivers nothing.</exception>
    public static CameraPicture GetPicture(int device, Size requested, BackgroundSettings? background,
        CancellationToken cancellationToken)
    {
        CameraFeed feed = Feed(device, requested);
        try
        {
            return feed.GetPicture(OpenTimeout, background, cancellationToken);
        }
        catch (InvalidOperationException ex)
        {
            // "Cannot be opened" alone does not help: say which cameras DO open and where the permission is.
            throw new InvalidOperationException($"{ex.Message} {CameraDiagnostics.Explain(device)}", ex);
        }
    }

    /// <summary>The running feed of the camera at that resolution; started (again) when there is none.</summary>
    /// <exception cref="InvalidOperationException">The camera records at another resolution (restarting would end the recording).</exception>
    private static CameraFeed Feed(int device, Size requested)
    {
        CameraFeed feed;
        CameraFeed? replaced = null;
        lock (Gate)
        {
            if (Feeds.TryGetValue(device, out var existing) && existing.Feed.IsRunning && existing.Requested == requested)
            {
                return existing.Feed;
            }
            if (existing.Feed is { IsRecording: true })
            {
                throw new InvalidOperationException(
                    $"Camera {device} is recording at another resolution. Stop the recording before changing Width / Height.");
            }
            // Not running any more (idle, failed) or another resolution: start again.
            replaced = existing.Feed;
            feed = new CameraFeed(() => Open(device, requested), IdleTimeout);
            Feeds[device] = (feed, requested);
        }
        // Outside the lock: stopping can wait for the driver; other cameras must not wait for it.
        replaced?.Dispose();
        return feed;
    }

    /// <summary>
    /// Records camera <paramref name="device"/> - its raw picture, every frame, in real time - into a video file. The
    /// camera is opened if it is not running; it keeps running until the recording is stopped.
    /// </summary>
    /// <exception cref="InvalidOperationException">Already recording, or another resolution is recording.</exception>
    /// <exception cref="IOException">The file cannot be written (e.g. open in a player).</exception>
    public static void StartRecording(int device, Size requested, string filePath, VideoFormat format)
    {
        VideoFileWriter.EnsureWritable(filePath);
        Feed(device, requested).StartRecording(device, filePath, format);
    }

    /// <summary>Stops the recording of camera <paramref name="device"/>; its final state, or null when it had none.</summary>
    public static CameraRecordingStatus? StopRecording(int device)
    {
        CameraFeed? feed;
        lock (Gate)
        {
            feed = Feeds.TryGetValue(device, out var existing) ? existing.Feed : null;
        }
        return feed?.StopRecording();
    }

    /// <summary>Every camera's recording - running, or the last one (how it ended) - by camera number.</summary>
    public static IReadOnlyList<CameraRecordingStatus> Recordings()
    {
        List<CameraFeed> feeds;
        lock (Gate)
        {
            feeds = Feeds.Values.Select(f => f.Feed).ToList();
        }
        return feeds.Select(f => f.Recording).OfType<CameraRecordingStatus>().OrderBy(r => r.Device).ToList();
    }

    private static VideoCapture Open(int device, Size requested)
    {
        var capture = new VideoCapture(device);
        if (capture.IsOpened() && requested.Width > 0 && requested.Height > 0)
        {
            capture.Set(VideoCaptureProperties.FrameWidth, requested.Width);
            capture.Set(VideoCaptureProperties.FrameHeight, requested.Height);
        }
        return capture;
    }

    /// <summary>Closes every camera (when the application exits).</summary>
    public static void CloseAll()
    {
        List<CameraFeed> feeds;
        lock (Gate)
        {
            feeds = Feeds.Values.Select(f => f.Feed).ToList();
            Feeds.Clear();
        }
        foreach (CameraFeed feed in feeds)
        {
            feed.Dispose();
        }
    }
}
