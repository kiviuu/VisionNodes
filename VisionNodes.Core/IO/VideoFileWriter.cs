using System.ComponentModel;
using OpenCvSharp;

namespace VisionNodes.Core.IO;

/// <summary>The video files VisionNodes writes (a batch run's result, a camera recording).</summary>
/// <remarks>
/// Only codecs that OpenCV's own FFmpeg build can ENCODE on every platform. H.264 is not among them: on Windows it
/// works only through the system's encoder, elsewhere it needs a separate library (OpenH264) - a format that works on
/// one computer and not on another would be a trap.
/// </remarks>
public enum VideoFormat
{
    [Description("MPEG-4 in .mp4: small files, plays almost everywhere. Lossy - not for masks you want to measure later.")]
    Mp4,

    [Description("Motion JPEG in .avi: every frame compressed on its own - nearly lossless, easy to step through, larger files.")]
    Avi,

    [Description("FFV1 in .mkv: lossless, the exact pixel values (masks, later measurements). Plays in VLC / ffmpeg.")]
    Mkv
}

public static class VideoFormats
{
    public static string Extension(VideoFormat format) => format switch
    {
        VideoFormat.Mp4 => ".mp4",
        VideoFormat.Avi => ".avi",
        VideoFormat.Mkv => ".mkv",
        _ => throw new ArgumentOutOfRangeException(nameof(format), format, null)
    };

    /// <summary>The codec's four-character code, as cv2.VideoWriter_fourcc takes it (the Python export uses it too).</summary>
    public static string FourCCText(VideoFormat format) => format switch
    {
        VideoFormat.Mp4 => "mp4v",
        VideoFormat.Avi => "MJPG",
        VideoFormat.Mkv => "FFV1",
        _ => throw new ArgumentOutOfRangeException(nameof(format), format, null)
    };

    /// <summary>The format a file name asks for (".mkv" -> Mkv); null for any other extension.</summary>
    public static VideoFormat? FromPath(string path) =>
        Enum.GetValues<VideoFormat>().Cast<VideoFormat?>()
            .FirstOrDefault(f => string.Equals(Extension(f!.Value), Path.GetExtension(path), StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// Writes frames into one video file. The size is taken from the first frame; the frames may be any image the
/// pipeline produces (gray, colour, with alpha) - they are converted to what a video holds: 8-bit BGR.
/// </summary>
/// <remarks>
/// <para>
/// Odd sizes: the encoders work on 2 x 2 blocks, and OpenCV silently CUTS OFF the last row / column of an odd-sized
/// frame. The writer pads such frames with one black row / column instead - nothing of the picture is lost.
/// </para>
/// <para>
/// A frame of another size than the first (a pipeline whose result size depends on the content) is scaled to the
/// first frame's size: a video has one size for all its frames.
/// </para>
/// <para>Not thread-safe: one writer, one thread (a batch run's single consumer, a camera's reader thread).</para>
/// </remarks>
public sealed class VideoFileWriter : IDisposable
{
    private VideoWriter? _writer;
    private Size _sourceSize;
    private bool _disposed;

    /// <param name="framesPerSecond">How fast the video plays.</param>
    /// <exception cref="IOException">The file exists and cannot be replaced (e.g. open in a player).</exception>
    public VideoFileWriter(string path, VideoFormat format, double framesPerSecond)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!(framesPerSecond > 0 && double.IsFinite(framesPerSecond)))
        {
            throw new ArgumentOutOfRangeException(nameof(framesPerSecond), framesPerSecond, "The frame rate must be positive.");
        }
        FilePath = Path.GetFullPath(path);
        Format = format;
        FramesPerSecond = framesPerSecond;
        EnsureWritable(FilePath);
    }

    /// <summary>
    /// Fails now, not at the first frame: the folder is created, and a file another program holds open (a player) is
    /// found before any work is done. Opening an existing file for writing does not change it.
    /// </summary>
    /// <exception cref="IOException">The file or its folder cannot be written.</exception>
    /// <exception cref="UnauthorizedAccessException">No permission to write there.</exception>
    public static void EnsureWritable(string path)
    {
        string fullPath = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        if (File.Exists(fullPath))
        {
            using var check = new FileStream(fullPath, FileMode.Open, FileAccess.Write, FileShare.None);
        }
    }

    public string FilePath { get; }

    public VideoFormat Format { get; }

    public double FramesPerSecond { get; }

    /// <summary>How many frames were written so far.</summary>
    public int FrameCount { get; private set; }

    /// <summary>The size of the frames in the file (even width and height); empty before the first frame.</summary>
    public Size FrameSize { get; private set; }

    /// <summary>Appends <paramref name="image"/> (not changed; any type the pipeline produces).</summary>
    /// <exception cref="IOException">The encoder cannot be started (file or codec).</exception>
    public void Write(Mat image)
    {
        ArgumentNullException.ThrowIfNull(image);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (image.Empty())
        {
            throw new ArgumentException("The frame is empty.", nameof(image));
        }
        if (_writer is null)
        {
            _sourceSize = image.Size();
            FrameSize = new Size(_sourceSize.Width + _sourceSize.Width % 2, _sourceSize.Height + _sourceSize.Height % 2);
            _writer = new VideoWriter(FilePath, FourCC.FromString(VideoFormats.FourCCText(Format)), FramesPerSecond, FrameSize, isColor: true);
            if (!_writer.IsOpened())
            {
                _writer.Dispose();
                _writer = null;
                throw new IOException($"The video '{Path.GetFileName(FilePath)}' cannot be written ({Format}).");
            }
        }
        if (image.Type() == MatType.CV_8UC3 && image.Size() == FrameSize)
        {
            _writer.Write(image); // the usual case: nothing to convert, no copy
        }
        else
        {
            using Mat frame = ToVideoFrame(image);
            _writer.Write(frame);
        }
        FrameCount++;
    }

    /// <summary>
    /// The image as the encoder takes it: 8-bit BGR. Thread-safe and independent of the writer - a batch run converts
    /// in its parallel workers, so the single writer thread only encodes. Returns a new Mat (the caller owns it).
    /// </summary>
    public static Mat ToBgr8(Mat image)
    {
        Mat eightBit = image.Depth() == MatType.CV_8U ? image : new Mat();
        try
        {
            if (image.Depth() != MatType.CV_8U)
            {
                // Pipeline images are 8-bit; anything else (floats from a custom node) is saturated to 0..255.
                image.ConvertTo(eightBit, MatType.CV_8U);
            }
            var bgr = new Mat();
            switch (eightBit.Channels())
            {
                case 1:
                    Cv2.CvtColor(eightBit, bgr, ColorConversionCodes.GRAY2BGR);
                    break;
                case 4:
                    Cv2.CvtColor(eightBit, bgr, ColorConversionCodes.BGRA2BGR);
                    break;
                default:
                    eightBit.CopyTo(bgr);
                    break;
            }
            return bgr;
        }
        finally
        {
            if (!ReferenceEquals(eightBit, image))
            {
                eightBit.Dispose();
            }
        }
    }

    /// <summary>8-bit BGR, the first frame's size, padded to even width and height.</summary>
    private Mat ToVideoFrame(Mat image)
    {
        Mat frame = image.Type() == MatType.CV_8UC3 ? image.Clone() : ToBgr8(image);
        if (frame.Size() != _sourceSize)
        {
            Mat scaled = new();
            Cv2.Resize(frame, scaled, _sourceSize, interpolation: InterpolationFlags.Area);
            frame.Dispose();
            frame = scaled;
        }
        if (FrameSize != _sourceSize)
        {
            Mat padded = new();
            Cv2.CopyMakeBorder(frame, padded, 0, FrameSize.Height - _sourceSize.Height, 0, FrameSize.Width - _sourceSize.Width,
                BorderTypes.Constant, Scalar.Black);
            frame.Dispose();
            frame = padded;
        }
        return frame;
    }

    /// <summary>Finishes the file (the container's index is written here - a video that is not disposed may not play).</summary>
    public void Dispose()
    {
        _disposed = true;
        _writer?.Release();
        _writer?.Dispose();
        _writer = null;
    }
}
