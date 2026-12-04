using OpenCvSharp;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.IO;
using VisionNodes.Core.Model;

namespace VisionNodes.Core.Nodes.IO;

/// <summary>A frame of a video, as a batch run hands it to its copy of the node.</summary>
/// <param name="Image">The decoded frame (owned by the batch runner; the node outputs a copy).</param>
internal sealed record VideoFrame(Mat Image, int Frame, double Time);

/// <summary>
/// A video file as the source of a pipeline: the editor shows one frame (Preview frame), a batch run processes every
/// n-th frame between First and Last - for example to turn recordings into a training data set.
/// </summary>
/// <remarks>
/// <para>
/// Like <see cref="ImageFolderNode"/>: the editor evaluates the node normally (it seeks to the preview frame), a batch
/// run sets <see cref="BatchFrame"/> on its private copy. The batch reads the video ONCE, in order (seeking to every
/// frame would decode the same stretch of a compressed video again and again), and hands the frames to the workers.
/// </para>
/// <para>Frame and Time are outputs too: in a batch run they become columns of measurements.csv.</para>
/// </remarks>
[Node("io.video", "Video", Category = "Input/Output",
    Description = "Frames of a video file: the editor shows one, a batch run processes every n-th frame.")]
public sealed class VideoNode : Node
{
    public const string OutputPort = "out";
    public const string FramePort = "frame";
    public const string TimePort = "time";

    public VideoNode()
    {
        AddOutput(OutputPort, "Image", PortType.Image);
        AddOutput(FramePort, "Frame", PortType.Number);
        AddOutput(TimePort, "Time (s)", PortType.Number);
    }

    [Param("File", Kind = ParamKind.FilePath, Files = FileKind.Video)]
    public string? FilePath { get => _filePath; set => SetParameter(ref _filePath, value); }
    private string? _filePath;

    [Param("Every n-th frame", Min = 1, Max = 1000,
        Description = "A batch run processes every n-th frame: 1 = all of them, 25 = about one per second of a 25 fps video.")]
    public int Step { get => _step; set => SetParameter(ref _step, value); }
    private int _step = 10;

    [Param("First frame", Min = 0, Description = "A batch run starts here (0 = the beginning).")]
    public int First { get => _first; set => SetParameter(ref _first, value); }
    private int _first;

    [Param("Last frame", Min = 0, Description = "A batch run stops after this frame; 0 = at the end of the video.")]
    public int Last { get => _last; set => SetParameter(ref _last, value); }
    private int _last;

    [Param("Preview frame", Min = 0, Description = "Which frame the editor shows (0 = the first).")]
    public int PreviewFrame { get => _previewFrame; set => SetParameter(ref _previewFrame, value); }
    private int _previewFrame;

    /// <summary>
    /// The frame to process in a batch run; null in the editor. Not a [Param]: never saved or shown - only the batch
    /// runner sets it, on its private copy. Through SetParameter, so the copy gets a new Version and is recomputed.
    /// </summary>
    internal VideoFrame? BatchFrame
    {
        get => _batchFrame;
        set => SetParameter(ref _batchFrame, value);
    }
    private VideoFrame? _batchFrame;

    /// <summary>The frames a batch run processes (opens the file to read its length).</summary>
    /// <exception cref="InvalidOperationException">No file, or no frame in the range.</exception>
    /// <exception cref="InvalidDataException">The file is not a readable video.</exception>
    public IReadOnlyList<int> PlanFrames()
    {
        string path = RequirePath();
        using VideoCapture capture = VideoFile.Open(path);
        return VideoFile.PlanFrames((int)capture.Get(VideoCaptureProperties.FrameCount), First, Last, Step);
    }

    /// <summary>The video's frames per second as the file states it; 0 when it does not tell.</summary>
    /// <exception cref="InvalidOperationException">No file selected.</exception>
    /// <exception cref="InvalidDataException">The file is not a readable video.</exception>
    public double ReadFrameRate()
    {
        using VideoCapture capture = VideoFile.Open(RequirePath());
        double fps = capture.Fps;
        return double.IsFinite(fps) && fps > 0 ? fps : 0;
    }

    private string RequirePath() =>
        string.IsNullOrWhiteSpace(FilePath) ? throw new InvalidOperationException("No video selected.") : FilePath;

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        if (BatchFrame is { } given)
        {
            outputs.SetImage(OutputPort, given.Image.Clone()); // the runner disposes its frame; the cache owns this copy
            outputs.SetNumber(FramePort, given.Frame);
            outputs.SetNumber(TimePort, given.Time);
            return;
        }

        using VideoCapture capture = VideoFile.Open(RequirePath());
        int count = (int)capture.Get(VideoCaptureProperties.FrameCount);
        int frame = PreviewFrame;
        if (count > 0 && frame >= count)
        {
            throw new InvalidOperationException($"Preview frame {frame} is past the end: the video has {count} frames (0..{count - 1}).");
        }
        outputs.SetImage(OutputPort, VideoFile.ReadFrame(capture, frame));
        outputs.SetNumber(FramePort, frame);
        outputs.SetNumber(TimePort, VideoFile.TimeOf(frame, capture.Fps));
    }
}
