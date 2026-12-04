using OpenCvSharp;
using VisionNodes.Core.IO;

namespace VisionNodes.Core.Tests.IO;

/// <summary>
/// Recording without a camera: a long video file stands in for the device (CameraFeed reads any VideoCapture) - no
/// test switches on the camera of whoever runs the tests.
/// </summary>
public sealed class CameraRecordingTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "visionnodes-recording", Guid.NewGuid().ToString("N"));
    private readonly string _source;

    public CameraRecordingTests()
    {
        Directory.CreateDirectory(_folder);
        // Long enough that the feed is still reading when the test starts recording (a file is read much faster
        // than a camera delivers).
        _source = Path.Combine(_folder, "camera.avi");
        using var writer = new VideoWriter(_source, FourCC.MJPG, 10, new Size(320, 240));
        for (int i = 0; i < 1500; i++)
        {
            using var frame = new Mat(240, 320, MatType.CV_8UC3, Scalar.All(i % 250));
            writer.Write(frame);
        }
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
            // Temporary files: left for the system's cleanup.
        }
    }

    private static int CountFrames(string path)
    {
        using var capture = new VideoCapture(path);
        Assert.True(capture.IsOpened(), $"'{path}' does not open as a video.");
        int count = 0;
        using var frame = new Mat();
        while (capture.Read(frame) && !frame.Empty())
        {
            count++;
        }
        return count;
    }

    [Fact]
    public void Pacer_KeepsRealTime_WhateverTheCameraDelivers()
    {
        var pacer = new FramePacer(10); // a frame every 0.1 s
        Assert.Equal(1, pacer.Due(TimeSpan.Zero));                    // the first frame
        Assert.Equal(0, pacer.Due(TimeSpan.FromSeconds(0.05)));       // too early: dropped
        Assert.Equal(1, pacer.Due(TimeSpan.FromSeconds(0.12)));       // on time
        Assert.Equal(2, pacer.Due(TimeSpan.FromSeconds(0.31)));       // the camera was late: written twice
        Assert.Equal(50, pacer.Due(TimeSpan.FromSeconds(100)));       // a long stall: at most 5 s of copies...
        Assert.Equal(0, pacer.Due(TimeSpan.FromSeconds(100.05)));     // ...and the rest is skipped, not caught up
        Assert.Equal(1, pacer.Due(TimeSpan.FromSeconds(100.1)));
    }

    [Fact]
    public void Recording_WritesTheCameraPicture_UntilStopped()
    {
        string path = Path.Combine(_folder, "recorded.mkv");
        using var feed = new CameraFeed(() => new VideoCapture(_source), TimeSpan.FromSeconds(5));
        using (feed.GetFrame(TimeSpan.FromSeconds(10), CancellationToken.None))
        {
        }

        feed.StartRecording(0, path, VideoFormat.Mkv);
        Assert.True(feed.IsRecording);
        Thread.Sleep(300);
        CameraRecordingStatus status = feed.StopRecording()!;

        Assert.False(status.IsRecording);
        Assert.Null(status.Error);
        Assert.Equal(path, status.FilePath);
        Assert.True(status.Frames >= 1, "Nothing was recorded.");
        Assert.Equal(status.Frames, CountFrames(path)); // the file is finished and holds what the status says
        Assert.False(feed.IsRecording);
    }

    [Fact]
    public void Recording_EndsWithTheCamera_AndTheFileIsFinished()
    {
        string path = Path.Combine(_folder, "until the end.avi");
        using var feed = new CameraFeed(() => new VideoCapture(_source), TimeSpan.FromSeconds(5));
        using (feed.GetFrame(TimeSpan.FromSeconds(10), CancellationToken.None))
        {
        }
        feed.StartRecording(0, path, VideoFormat.Avi);

        // The file runs out like an unplugged camera: the feed stops, and the recording with it.
        Assert.True(SpinWait.SpinUntil(() => !feed.IsRunning, TimeSpan.FromSeconds(60)));
        CameraRecordingStatus status = feed.Recording!;

        Assert.False(status.IsRecording);
        Assert.Contains("stopped delivering", status.Error);
        Assert.True(CountFrames(path) >= 1);
    }

    [Fact]
    public void ASecondRecording_OfTheSameCamera_IsRefused()
    {
        using var feed = new CameraFeed(() => new VideoCapture(_source), TimeSpan.FromSeconds(5));
        using (feed.GetFrame(TimeSpan.FromSeconds(10), CancellationToken.None))
        {
        }
        feed.StartRecording(0, Path.Combine(_folder, "a.mp4"), VideoFormat.Mp4);

        Assert.Throws<InvalidOperationException>(() => feed.StartRecording(0, Path.Combine(_folder, "b.mp4"), VideoFormat.Mp4));
        feed.StopRecording();
    }
}
