using System.ComponentModel;
using VisionNodes.Core.Algorithms;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;

namespace VisionNodes.Core.Nodes.IO;

/// <summary>The annotation format of a data set.</summary>
public enum DatasetFormat
{
    [Description("Ultralytics YOLO: one .txt per image (class and normalized box or polygon) plus data.yaml.")]
    Yolo,

    [Description("COCO: one JSON file per split (instances_train.json, instances_val.json) with boxes and polygons.")]
    Coco
}

/// <summary>What is written for every object.</summary>
public enum AnnotationShape
{
    [Description("Bounding boxes: for object detection.")]
    Boxes,

    [Description("Outlines (polygons): for instance segmentation. COCO also gets the box of every object.")]
    Polygons
}

/// <summary>
/// Turns the pipeline into a training data set: a batch run saves the image of every item into images/train or
/// images/val and the objects (a label map) as YOLO or COCO annotations of one class.
/// </summary>
/// <remarks>
/// <para>
/// Like <see cref="OutputNode"/> it is a sink: the editor only counts the objects (and checks that the label map
/// fits the image); writing happens in a batch run only. The batch runner reads both inputs from the evaluation
/// cache - the same way it reads the Output node's image - so nothing is copied for the node.
/// </para>
/// <para>
/// The objects come as LABELS, not as a mask (like Object features): one label = one annotated object, so what
/// "Filter objects" or watershed decided is exactly what ends up in the data set. A mask goes through
/// Connected components first.
/// </para>
/// <para>
/// The split into train / val is planned BEFORE the run (BatchPlan), from the seed: the same settings give the
/// same split every time, whatever order the parallel workers finish in.
/// </para>
/// </remarks>
[Node("io.dataset", "Dataset", Category = "Input/Output",
    Description = "A batch run writes a training data set: the images plus YOLO or COCO annotations of the objects, split into train and val.")]
public sealed class DatasetNode : Node
{
    public const string ImagePort = "image";
    public const string ObjectsPort = "objects";
    public const string CountPort = "count";

    public DatasetNode()
    {
        AddInput(ImagePort, "Image", PortType.Image);
        AddInput(ObjectsPort, "Objects", PortType.Labels);
        AddOutput(CountPort, "Objects", PortType.Number);
    }

    [Param("Folder", Kind = ParamKind.FolderPath,
        Description = "The data set's folder (created if missing): images/, labels/ or annotations/ go inside.")]
    public string? Folder
    {
        get => _folder;
        set => SetParameter(ref _folder, value);
    }
    private string? _folder;

    [Param("Format")]
    public DatasetFormat Format
    {
        get => _format;
        set => SetParameter(ref _format, value);
    }
    private DatasetFormat _format = DatasetFormat.Yolo;

    [Param("Shapes")]
    public AnnotationShape Shapes
    {
        get => _shapes;
        set => SetParameter(ref _shapes, value);
    }
    private AnnotationShape _shapes = AnnotationShape.Boxes;

    [Param("Class", Description = "The name of the objects' class (one class per data set), e.g. fire.")]
    public string ClassName
    {
        get => _className;
        set => SetParameter(ref _className, value);
    }
    private string _className = "object";

    [Param("Image format", Description = "How the images are saved. JPEG (quality 95) is the usual choice for photos and video frames.")]
    public OutputFormat ImageFormat
    {
        get => _imageFormat;
        set => SetParameter(ref _imageFormat, value);
    }
    private OutputFormat _imageFormat = OutputFormat.Jpeg;

    [Param("Validation (%)", Min = 0, Max = 90,
        Description = "Share of the images that go to the validation split (images/val); the rest is for training.")]
    public int ValidationPercent
    {
        get => _validationPercent;
        set => SetParameter(ref _validationPercent, value);
    }
    private int _validationPercent = 20;

    [Param("Keep together", Min = 1, Max = 10000,
        Description = "Consecutive images that always land in the same split. For video frames use e.g. the frames of a few seconds: " +
                      "neighbouring frames are nearly identical, and one in train with its neighbour in val would make the validation too optimistic.")]
    public int KeepTogether
    {
        get => _keepTogether;
        set => SetParameter(ref _keepTogether, value);
    }
    private int _keepTogether = 1;

    [Param("Seed", Min = 0, Max = 100000, Description = "The same seed gives the same split; change it for a different random split.")]
    public int Seed
    {
        get => _seed;
        set => SetParameter(ref _seed, value);
    }
    private int _seed = 1;

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        var image = inputs.GetImage(ImagePort);
        var labels = inputs.GetImage(ObjectsPort);
        // Checked here, not only in the batch: the editor shows the problem on the node right away.
        if (image.Size() != labels.Size())
        {
            throw new InvalidOperationException(
                $"The objects ({labels.Width}x{labels.Height}) must have the size of the image ({image.Width}x{image.Height}).");
        }
        outputs.SetNumber(CountPort, LabelRegions.Find(labels).Count);
    }
}
