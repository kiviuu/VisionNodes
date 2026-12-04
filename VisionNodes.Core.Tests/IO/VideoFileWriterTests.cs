using OpenCvSharp;
using VisionNodes.Core.IO;

namespace VisionNodes.Core.Tests.IO;

public sealed class VideoFileWriterTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "visionnodes-video-writer", Guid.NewGuid().ToString("N"));

    public VideoFileWriterTests() => Directory.CreateDirectory(_folder);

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

    private static List<Mat> ReadAll(string path)
    {
        using var capture = new VideoCapture(path);
        Assert.True(capture.IsOpened(), $"'{path}' does not open as a video.");
        var frames = new List<Mat>();
        while (true)
        {
            var frame = new Mat();
            if (!capture.Read(frame) || frame.Empty())
            {
                frame.Dispose();
                return frames;
            }
            frames.Add(frame);
        }
    }

    [Theory]
    [InlineData(VideoFormat.Mp4)]
    [InlineData(VideoFormat.Avi)]
    [InlineData(VideoFormat.Mkv)]
    public void EveryFormat_WritesAVideoThatOpensAgain(VideoFormat format)
    {
        string path = Path.Combine(_folder, "clip" + VideoFormats.Extension(format));
        using (var writer = new VideoFileWriter(path, format, 12))
        {
            for (int i = 0; i < 5; i++)
            {
                using var frame = new Mat(48, 64, MatType.CV_8UC3, new Scalar(i * 40, 100, 200));
                writer.Write(frame);
            }
            Assert.Equal(5, writer.FrameCount);
        }

        List<Mat> frames = ReadAll(path);
        Assert.Equal(5, frames.Count);
        Assert.All(frames, f => Assert.Equal(new Size(64, 48), f.Size()));
        using var capture = new VideoCapture(path);
        Assert.Equal(12, capture.Fps, 1);
        frames.ForEach(f => f.Dispose());
    }

    [Fact]
    public void Mkv_IsLossless_AndGrayFramesBecomeColour()
    {
        string path = Path.Combine(_folder, "mask.mkv");
        using var mask = new Mat(48, 64, MatType.CV_8UC1, Scalar.All(0));
        Cv2.Circle(mask, new Point(30, 20), 12, Scalar.All(255), -1);
        using var noise = new Mat(48, 64, MatType.CV_8UC3);
        Cv2.Randu(noise, Scalar.All(0), Scalar.All(256));
        using (var writer = new VideoFileWriter(path, VideoFormat.Mkv, 10))
        {
            writer.Write(mask);
            writer.Write(noise);
        }

        List<Mat> frames = ReadAll(path);
        using Mat expected = new();
        Cv2.CvtColor(mask, expected, ColorConversionCodes.GRAY2BGR);
        Assert.Equal(0, Cv2.Norm(expected, frames[0], NormTypes.INF));
        Assert.Equal(0, Cv2.Norm(noise, frames[1], NormTypes.INF)); // exact values: masks can be measured again
        frames.ForEach(f => f.Dispose());
    }

    [Fact]
    public void AnOddSize_IsPaddedWithBlack_NotCutOff()
    {
        // The encoders would drop the last row and column of 33 x 21; the writer adds a black one instead.
        string path = Path.Combine(_folder, "odd.mkv");
        using var image = new Mat(21, 33, MatType.CV_8UC3, new Scalar(10, 200, 90));
        using (var writer = new VideoFileWriter(path, VideoFormat.Mkv, 10))
        {
            writer.Write(image);
            Assert.Equal(new Size(34, 22), writer.FrameSize);
        }

        Mat frame = Assert.Single(ReadAll(path));
        using (frame)
        {
            Assert.Equal(new Size(34, 22), frame.Size());
            using Mat picture = new(frame, new Rect(0, 0, 33, 21));
            Assert.Equal(0, Cv2.Norm(image, picture, NormTypes.INF)); // all of the picture is there
            Assert.Equal(new Vec3b(0, 0, 0), frame.At<Vec3b>(21, 33));
        }
    }

    [Fact]
    public void FramesOfAnotherSize_AreScaledToTheFirst()
    {
        string path = Path.Combine(_folder, "sizes.avi");
        using (var writer = new VideoFileWriter(path, VideoFormat.Avi, 10))
        {
            using var first = new Mat(48, 64, MatType.CV_8UC3, Scalar.All(50));
            using var bigger = new Mat(96, 128, MatType.CV_8UC3, Scalar.All(200));
            writer.Write(first);
            writer.Write(bigger);
        }

        List<Mat> frames = ReadAll(path);
        Assert.Equal(2, frames.Count);
        Assert.All(frames, f => Assert.Equal(new Size(64, 48), f.Size()));
        frames.ForEach(f => f.Dispose());
    }

    [Fact]
    public void AFileHeldOpenByAnotherProgram_IsReportedAtOnce()
    {
        string path = Path.Combine(_folder, "playing.mp4");
        File.WriteAllText(path, "");
        using var player = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);

        Assert.ThrowsAny<IOException>(() => new VideoFileWriter(path, VideoFormat.Mp4, 25));
    }

    [Fact]
    public void TheFormat_FollowsTheFileExtension()
    {
        Assert.Equal(VideoFormat.Mkv, VideoFormats.FromPath(@"C:\a\b.MKV"));
        Assert.Equal(VideoFormat.Mp4, VideoFormats.FromPath("clip.mp4"));
        Assert.Null(VideoFormats.FromPath("clip.mov"));
    }
}
