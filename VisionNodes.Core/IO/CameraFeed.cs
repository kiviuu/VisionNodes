using OpenCvSharp;

namespace VisionNodes.Core.IO;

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
    private long _frameNumber;
    private string? _error;
    private bool _stopped;

    private volatile bool _stopRequested;
    private long _lastUsed = Environment.TickCount64;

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
        Interlocked.Exchange(ref _lastUsed, Environment.TickCount64);
        long deadline = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
        lock (_gate)
        {
            while (_latest is null)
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
            return _latest.Clone();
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

    private void ReadLoop()
    {
        VideoCapture? capture = null;
        Mat buffer = new();
        try
        {
            capture = _open();
            if (!capture.IsOpened())
            {
                Stop("The camera cannot be opened: is it connected, and not used by another application?");
                return;
            }
            int failed = 0;
            while (!_stopRequested)
            {
                if (Environment.TickCount64 - Interlocked.Read(ref _lastUsed) > IdleTimeout.TotalMilliseconds)
                {
                    break; // nobody watches: free the camera
                }
                if (!capture.Read(buffer) || buffer.Empty())
                {
                    if (++failed >= MaxFailedReads)
                    {
                        Stop("The camera stopped delivering pictures (unplugged, or taken by another application?).");
                        return;
                    }
                    Thread.Sleep(10);
                    continue;
                }
                failed = 0;
                lock (_gate)
                {
                    if (_stopRequested)
                    {
                        break; // Dispose already freed the latest frame: do not put a new one there
                    }
                    // Swap instead of copy: the new frame becomes the latest, the old one the next read buffer.
                    (_latest, buffer) = (buffer, _latest ?? new Mat());
                    _frameNumber++;
                    Monitor.PulseAll(_gate);
                }
            }
            Stop(null);
        }
        catch (Exception ex)
        {
            Stop($"The camera failed: {ex.Message}");
        }
        finally
        {
            capture?.Dispose(); // releases the device (the camera's light goes off)
            buffer.Dispose();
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
        CameraFeed feed;
        CameraFeed? replaced = null;
        lock (Gate)
        {
            if (Feeds.TryGetValue(device, out var existing) && existing.Feed.IsRunning && existing.Requested == requested)
            {
                feed = existing.Feed;
            }
            else
            {
                // Not running any more (idle, failed) or another resolution: start again.
                replaced = existing.Feed;
                feed = new CameraFeed(() => Open(device, requested), IdleTimeout);
                Feeds[device] = (feed, requested);
            }
        }
        // Outside the lock: stopping can wait for the driver; other cameras must not wait for it.
        replaced?.Dispose();
        try
        {
            return feed.GetFrame(OpenTimeout, cancellationToken);
        }
        catch (InvalidOperationException ex)
        {
            // "Cannot be opened" alone does not help: say which cameras DO open and where the permission is.
            throw new InvalidOperationException($"{ex.Message} {CameraDiagnostics.Explain(device)}", ex);
        }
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
