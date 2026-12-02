using OpenCvSharp;

namespace VisionNodes.Core.IO;

/// <summary>Reading video files with OpenCV (VideoCapture; FFmpeg underneath on every platform).</summary>
public static class VideoFile
{
    public static IReadOnlyList<string> SupportedExtensions { get; } =
        [".mp4", ".avi", ".mov", ".mkv", ".wmv", ".webm", ".m4v", ".mpg", ".mpeg"];

    public static bool HasVideoExtension(string path) =>
        SupportedExtensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    /// <summary>Opens a video; the caller disposes it.</summary>
    /// <exception cref="InvalidDataException">The file cannot be read as a video.</exception>
    public static VideoCapture Open(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"'{Path.GetFileName(path)}' does not exist.", path);
        }
        var capture = new VideoCapture(path);
        if (!capture.IsOpened())
        {
            capture.Dispose();
            throw new InvalidDataException($"'{Path.GetFileName(path)}' cannot be opened as a video.");
        }
        return capture;
    }

    /// <summary>
    /// The frames to process: every <paramref name="step"/>-th one from <paramref name="first"/> to
    /// <paramref name="last"/> (0 = to the end). The frame count is the container's: for a few formats it is an
    /// estimate - reading stops at the real end anyway.
    /// </summary>
    /// <exception cref="InvalidOperationException">No frame in that range, or the video does not tell its length.</exception>
    public static IReadOnlyList<int> PlanFrames(int frameCount, int first, int last, int step)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(step, 1);
        if (frameCount <= 0)
        {
            throw new InvalidOperationException("The video does not tell how many frames it has.");
        }
        int end = last > 0 ? Math.Min(last, frameCount - 1) : frameCount - 1;
        if (first < 0 || first > end)
        {
            throw new InvalidOperationException($"The first frame ({first}) lies after the last one ({end}); the video has {frameCount} frames.");
        }
        var frames = new List<int>();
        for (int frame = first; frame <= end; frame += step)
        {
            frames.Add(frame);
        }
        return frames;
    }

    /// <summary>One frame (seeks to it - fine for a preview; a batch reads the video in order instead).</summary>
    /// <exception cref="InvalidOperationException">The video has no such frame.</exception>
    public static Mat ReadFrame(VideoCapture capture, int frame)
    {
        capture.Set(VideoCaptureProperties.PosFrames, frame);
        var image = new Mat();
        if (!capture.Read(image) || image.Empty())
        {
            image.Dispose();
            throw new InvalidOperationException($"The video has no frame {frame}.");
        }
        return image;
    }

    /// <summary>Seconds from the start of the video at <paramref name="frame"/> (0 when it does not tell its frame rate).</summary>
    public static double TimeOf(int frame, double fps) => fps > 0 ? frame / fps : 0;
}
