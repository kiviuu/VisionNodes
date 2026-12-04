using System.ComponentModel;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.IO;
using VisionNodes.Core.Model;

namespace VisionNodes.Core.Nodes.IO;

/// <summary>File format of the images saved by a batch run.</summary>
public enum OutputFormat
{
    [Description("Lossless; the safe default (masks and labels keep exact values).")]
    Png,

    [Description("Lossy (quality 95): small files for photos; never for masks you want to measure later.")]
    Jpeg,

    [Description("Lossless, common in microscopy and scanning.")]
    Tiff,

    [Description("Uncompressed.")]
    Bmp
}

/// <summary>
/// What a batch run makes of the Output node's images: one file per image, or one video of all of them.
/// </summary>
/// <remarks>
/// A separate enum from <see cref="OutputFormat"/>: that one is "an image file format" and is used by the Dataset node
/// too, where a video makes no sense. The image members keep the names of OutputFormat, so projects saved before the
/// video formats existed ("Png", "Jpeg"...) still load.
/// </remarks>
public enum ResultFormat
{
    [Description("One file per image. Lossless; the safe default (masks and labels keep exact values).")]
    Png,

    [Description("One file per image. Lossy (quality 95): small files for photos; never for masks you want to measure later.")]
    Jpeg,

    [Description("One file per image. Lossless, common in microscopy and scanning.")]
    Tiff,

    [Description("One file per image. Uncompressed.")]
    Bmp,

    [Description("One video of all results, in order (MPEG-4 .mp4): small, plays almost everywhere. Lossy.")]
    Mp4Video,

    [Description("One video of all results, in order (Motion JPEG .avi): nearly lossless, larger files.")]
    AviVideo,

    [Description("One video of all results, in order (FFV1 .mkv): lossless - exact pixel values. Plays in VLC / ffmpeg.")]
    MkvVideo
}

public static class ResultFormats
{
    /// <summary>The image file format; null for a video.</summary>
    public static OutputFormat? ToImageFormat(ResultFormat format) => format switch
    {
        ResultFormat.Png => OutputFormat.Png,
        ResultFormat.Jpeg => OutputFormat.Jpeg,
        ResultFormat.Tiff => OutputFormat.Tiff,
        ResultFormat.Bmp => OutputFormat.Bmp,
        _ => null
    };

    /// <summary>The video format; null for image files.</summary>
    public static VideoFormat? ToVideoFormat(ResultFormat format) => format switch
    {
        ResultFormat.Mp4Video => VideoFormat.Mp4,
        ResultFormat.AviVideo => VideoFormat.Avi,
        ResultFormat.MkvVideo => VideoFormat.Mkv,
        _ => null
    };
}

/// <summary>
/// The result of the pipeline: whatever is connected here is "the output" - shown in the editor's
/// preview when no node is selected, and saved for every image by a batch run.
/// </summary>
/// <remarks>
/// <para>
/// It computes nothing and has no outputs: the image it represents is simply the output of the node
/// wired into it. Consumers look the value up through the graph (the connection feeding this input),
/// so no copy of a possibly large image is made.
/// </para>
/// <para>
/// The batch settings (folder, file name, format, CSV) are parameters of this node, i.e. part of the
/// project file. A saved project is then a complete, runnable job - for the batch window today and
/// for a command-line runner later. The editor never writes anything: saving happens only in a batch run.
/// </para>
/// <para>
/// "Exactly one, cannot be deleted" is an EDITOR rule (the editor creates it and refuses to delete
/// it). The graph itself allows any number, which keeps the door open for pipelines with several
/// named outputs later (e.g. a mask and a measurement image).
/// </para>
/// <para>
/// Input type Image accepts gray images and masks too (BinaryMask -> GrayImage -> Image); a label
/// map must go through "Colorize labels" first.
/// </para>
/// </remarks>
[Node("io.output", "Output", Category = "Input/Output",
    Description = "The pipeline result: shown in the preview when nothing is selected, saved by a batch run.")]
public sealed class OutputNode : Node
{
    public const string InputPort = "in";

    public OutputNode() => AddInput(InputPort, "Image", PortType.Image);

    [Param("Batch: folder", Kind = ParamKind.FolderPath,
        Description = "Where a batch run saves the results (created if missing). Existing files are overwritten. " +
                      "Empty with a Dataset node: the run writes only the data set.")]
    public string? Folder
    {
        get => _folder;
        set => SetParameter(ref _folder, value);
    }
    private string? _folder;

    [Param("Batch: file name",
        Description = "{name} = source file name without extension, {ext} = its extension, {index} = 1, 2, 3... " +
                      "A video result: {name} = the source video's (or folder's) name.")]
    public string FileName
    {
        get => _fileName;
        set => SetParameter(ref _fileName, value);
    }
    private string _fileName = "{name}";

    [Param("Batch: format")]
    public ResultFormat Format
    {
        get => _format;
        set => SetParameter(ref _format, value);
    }
    private ResultFormat _format = ResultFormat.Png;

    [Param("Batch: frame rate", Min = 0, Max = 240,
        Description = "Frames per second of a video result. 0 = automatic: a Video source's rate divided by its " +
                      "'Every n-th frame' (the film plays at the real speed); 10 for an image folder.")]
    public int FrameRate
    {
        get => _frameRate;
        set => SetParameter(ref _frameRate, value);
    }
    private int _frameRate;

    [Param("Batch: measurements CSV",
        Description = "Also write measurements.csv into the folder: one row per image, one column per number in the graph.")]
    public bool WriteCsv
    {
        get => _writeCsv;
        set => SetParameter(ref _writeCsv, value);
    }
    private bool _writeCsv = true;

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        // Nothing to compute. Being evaluated still matters: the node gets the status Succeeded
        // when its input has a value and Skipped when it is not connected - visible on the canvas.
    }
}
