using System.ComponentModel;
using OpenCvSharp;
using VisionNodes.Core.Algorithms;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;

namespace VisionNodes.Core.Nodes.Segmentation;

/// <summary>Which neighbours make two foreground pixels "touch".</summary>
public enum Connectivity
{
    [Description("Only up, down, left, right. Diagonal neighbours are separate objects.")]
    Four,

    [Description("Also the four diagonals. Two pixels touching at a corner are one object.")]
    Eight
}

internal static class ConnectivityExtensions
{
    public static PixelConnectivity ToOpenCv(this Connectivity connectivity) => connectivity switch
    {
        Connectivity.Four => PixelConnectivity.Connectivity4,
        Connectivity.Eight => PixelConnectivity.Connectivity8,
        _ => throw new ArgumentOutOfRangeException(nameof(connectivity), connectivity, null)
    };
}

[Node("segmentation.connected-components", "Connected components", Category = "Segmentation",
    Description = "Gives every separate object of a mask its own number (label): 1, 2, 3, ...; background = 0.")]
public sealed class ConnectedComponentsNode : Node
{
    public const string InputPort = "in";
    public const string LabelsPort = "labels";
    public const string CountPort = "count";

    public ConnectedComponentsNode()
    {
        AddInput(InputPort, "Mask", PortType.BinaryMask);
        AddOutput(LabelsPort, "Labels", PortType.Labels);
        AddOutput(CountPort, "Objects", PortType.Number);
    }

    [Param("Connectivity")]
    public Connectivity Connectivity
    {
        get => _connectivity;
        set => SetParameter(ref _connectivity, value);
    }
    private Connectivity _connectivity = Connectivity.Eight;

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        // Returns the number of labels INCLUDING the background label 0.
        int labelCount = Cv2.ConnectedComponents(inputs.GetImage(InputPort), outputs.CreateImage(LabelsPort),
            Connectivity.ToOpenCv(), MatType.CV_32S);
        outputs.SetNumber(CountPort, labelCount - 1);
    }
}

[Node("segmentation.remove-small-objects", "Remove small objects", Category = "Segmentation",
    Description = "Deletes objects with fewer pixels than the minimum area (noise, specks).")]
public sealed class RemoveSmallObjectsNode : Node
{
    public const string InputPort = "in";
    public const string OutputPort = "out";

    public RemoveSmallObjectsNode()
    {
        AddInput(InputPort, "Mask", PortType.BinaryMask);
        AddOutput(OutputPort, "Mask", PortType.BinaryMask);
    }

    // Logarithmic: "remove objects below 5, 50 or 5000 pixels" are equally reasonable choices.
    [Param("Minimum area", Min = 1, Max = 100_000, Logarithmic = true, Description = "In pixels.")]
    public int MinimumArea
    {
        get => _minimumArea;
        set => SetParameter(ref _minimumArea, value);
    }
    private int _minimumArea = 20;

    [Param("Connectivity")]
    public Connectivity Connectivity
    {
        get => _connectivity;
        set => SetParameter(ref _connectivity, value);
    }
    private Connectivity _connectivity = Connectivity.Eight;

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        int minimumArea = MinimumArea;
        Mat mask = inputs.GetImage(InputPort);

        // Intermediate results are local Mats: "using" frees them even if something throws.
        using var labels = new Mat();
        using var stats = new Mat();     // one row per label: left, top, width, height, area
        using var centroids = new Mat(); // required by the API, not used here
        int labelCount = Cv2.ConnectedComponentsWithStats(mask, labels, stats, centroids,
            Connectivity.ToOpenCv(), MatType.CV_32S);

        // Decide per LABEL (a few hundred entries), then apply per PIXEL with a table lookup.
        stats.GetArray(out int[] table); // small: copying it to a managed array is fine
        int columns = stats.Cols;
        var keep = new bool[labelCount]; // keep[0] (background) stays false
        for (int label = 1; label < labelCount; label++)
        {
            keep[label] = table[label * columns + (int)ConnectedComponentsTypes.Area] >= minimumArea;
        }

        Mat result = outputs.CreateImage(OutputPort);
        result.Create(mask.Rows, mask.Cols, MatType.CV_8UC1);
        ReadOnlySpan<int> ids = labels.AsSpan<int>(); // freshly allocated by OpenCV -> continuous
        Span<byte> pixels = result.AsSpan<byte>();
        for (int i = 0; i < ids.Length; i++)
        {
            pixels[i] = keep[ids[i]] ? (byte)255 : (byte)0;
        }
    }
}

[Node("segmentation.colorize-labels", "Colorize labels", Category = "Segmentation",
    Description = "Shows every object in its own colour (e.g. to save a visualisation).")]
public sealed class ColorizeLabelsNode : Node
{
    public const string InputPort = "in";
    public const string OutputPort = "out";

    public ColorizeLabelsNode()
    {
        AddInput(InputPort, "Labels", PortType.Labels);
        AddOutput(OutputPort, "Image", PortType.Image);
    }

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken) =>
        LabelColors.Colorize(inputs.GetImage(InputPort), outputs.CreateImage(OutputPort));
}
