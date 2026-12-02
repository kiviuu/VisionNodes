using OpenCvSharp;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.IO;
using VisionNodes.Core.Model;

namespace VisionNodes.Core.Nodes.IO;

/// <summary>
/// A camera as the source of the pipeline: the editor shows its picture live and recomputes the graph for every
/// new frame - to tune thresholds or filters on a real scene.
/// </summary>
/// <remarks>
/// <para>
/// The picture changes although no parameter does. The cache recomputes a node when its Version changes, so a new
/// frame is "announced" by <see cref="NextFrame"/>: it bumps the Version like a parameter change would - but no
/// parameter changes, so it is neither saved nor an undo step, and the project does not count as changed.
/// </para>
/// <para>
/// WHO calls NextFrame is the editor's business (it paces the frames to the speed of the pipeline); the node only
/// takes the newest frame from the shared <see cref="CameraFeeds"/> when it is evaluated.
/// </para>
/// <para>
/// SWITCHED OFF for now (Hidden): not in the palette, quick add or the add menu, because the live preview is not
/// fluent enough yet. It stays registered, so projects that contain a Camera node still open and run.
/// </para>
/// </remarks>
[Node("io.camera", "Camera", Category = "Input/Output", Hidden = true,
    Description = "Not available at the moment. A live camera picture: the editor recomputes the pipeline for every new frame.")]
public sealed class CameraNode : Node
{
    public const string OutputPort = "out";

    public CameraNode() => AddOutput(OutputPort, "Image", PortType.Image);

    [Param("Camera", Min = 0, Max = 9, Description = "Which camera: 0 = the first (usually the built-in one), 1 = the second...")]
    public int Device
    {
        get => _device;
        set => SetParameter(ref _device, value);
    }
    private int _device;

    [Param("Width", Min = 0, Max = 7680, Description = "Wished resolution; 0 = the camera's default. The camera may use the nearest size it supports.")]
    public int Width
    {
        get => _width;
        set => SetParameter(ref _width, value);
    }
    private int _width;

    [Param("Height", Min = 0, Max = 4320, Description = "Wished resolution; 0 = the camera's default.")]
    public int Height
    {
        get => _height;
        set => SetParameter(ref _height, value);
    }
    private int _height;

    [Param("Live", Description = "Recompute the pipeline for every new frame. Off: the last frame stays (a still picture to work on).")]
    public bool Live
    {
        get => _live;
        set => SetParameter(ref _live, value);
    }
    private bool _live = true;

    /// <summary>
    /// The next evaluation takes a new frame: <see cref="Node.Invalidate"/> gives the node a new Version, so the cache
    /// recomputes it and everything downstream.
    /// </summary>
    public void NextFrame() => Invalidate();

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        try
        {
            outputs.SetImage(OutputPort, CameraFeeds.GetFrame(Device, new Size(Width, Height), cancellationToken));
        }
        catch (InvalidOperationException ex)
        {
            throw new InvalidOperationException($"Camera {Device}: {ex.Message}", ex);
        }
    }
}
