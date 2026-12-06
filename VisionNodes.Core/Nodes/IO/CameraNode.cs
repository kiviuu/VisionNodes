using OpenCvSharp;
using VisionNodes.Core.Algorithms;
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
/// EXPERIMENTAL: with a heavy graph the live preview is not fluent. <see cref="FrameRate"/> lets the user ask for
/// fewer frames, so the editor stays responsive (every frame recomputes the graph).
/// </para>
/// <para>
/// Background subtraction runs on the camera's own reader thread (CameraFeed), which sees every frame in order -
/// the graph, at its own speed, would miss frames and teach the model a jerky scene.
/// </para>
/// </remarks>
[Node("io.camera", "Camera", Category = "Input/Output", Experimental = true,
    Description = "A live camera picture: the editor recomputes the pipeline for every new frame.")]
public sealed class CameraNode : Node
{
    public const string OutputPort = "out";
    public const string MovingPort = "moving";
    public const string BackgroundPort = "background";

    public CameraNode()
    {
        AddOutput(OutputPort, "Image", PortType.Image);
        // Only with Background on (MOG2 / KNN): optional outputs, empty otherwise.
        AddOutput(MovingPort, "Moving objects", PortType.BinaryMask, optional: true);
        AddOutput(BackgroundPort, "Background", PortType.Image, optional: true);
    }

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
    /// The most frames per second the editor asks for; 0 = none after the first (the picture stays, like Live off).
    /// </summary>
    /// <remarks>
    /// A normal parameter (it bumps the Version, so it is saved and undoable): a change computes the node once more,
    /// and that evaluation is what starts the frames again after 0 - nothing else would.
    /// </remarks>
    [Param("Frame rate", Min = 0, Max = 30, Step = 5,
        Description = "The most frames per second the preview takes (fewer when the graph is slower). Lower it when a heavy graph makes the editor sluggish; 0 = only one frame (like Live off).")]
    public int FrameRate
    {
        get => _frameRate;
        set => SetParameter(ref _frameRate, value);
    }
    private int _frameRate = 20;

    [Param("Background", Description = "Background subtraction: the Moving objects output (a mask) and the Background the model has learned. It learns from every frame of the camera, from the moment it is switched on. None = off.")]
    public BackgroundMethod Background { get => _background; set => SetParameter(ref _background, value); }
    private BackgroundMethod _background;

    [Param("History", Min = 1, Max = 5000, Description = "How many frames the background model remembers: more = a steadier background, slower to take in a change.")]
    public int History { get => _history; set => SetParameter(ref _history, value); }
    private int _history = 500;

    [Param("Threshold", Min = 0, Max = 2000, Description = "How different a pixel must be to count as moving: higher = less noise, smaller objects lost. 0 = the method's default (MOG2 16, KNN 400 - different scales).")]
    public double Threshold { get => _threshold; set => SetParameter(ref _threshold, value); }
    private double _threshold;

    [Param("Shadows")]
    public ShadowHandling Shadows { get => _shadows; set => SetParameter(ref _shadows, value); }
    private ShadowHandling _shadows;

    /// <summary>The background model's settings from the parameters.</summary>
    public BackgroundSettings BackgroundSettings => new(Background, History, Threshold, Shadows);

    /// <summary>
    /// The next evaluation takes a new frame: <see cref="Node.Invalidate"/> gives the node a new Version, so the cache
    /// recomputes it and everything downstream.
    /// </summary>
    public void NextFrame() => Invalidate();

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        BackgroundSettings background = BackgroundSettings;
        if (background.IsOn)
        {
            background.Validate();
        }
        try
        {
            CameraPicture picture = CameraFeeds.GetPicture(Device, new Size(Width, Height), background, cancellationToken);
            // Ownership of each Mat moves to the outputs (the evaluator disposes them).
            outputs.SetImage(OutputPort, picture.Image);
            if (picture.Moving is not null && picture.Background is not null)
            {
                outputs.SetImage(MovingPort, picture.Moving);
                outputs.SetImage(BackgroundPort, picture.Background);
            }
            else
            {
                picture.Moving?.Dispose();
                picture.Background?.Dispose();
            }
        }
        catch (InvalidOperationException ex)
        {
            throw new InvalidOperationException($"Camera {Device}: {ex.Message}", ex);
        }
    }
}
