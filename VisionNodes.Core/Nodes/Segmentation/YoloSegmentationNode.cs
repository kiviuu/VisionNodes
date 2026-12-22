using OpenCvSharp;
using VisionNodes.Core.Algorithms;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.IO;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.Detection;

namespace VisionNodes.Core.Nodes.Segmentation;

[Node("segmentation.yolo", "YOLO segmentation", Category = "Segmentation", Experimental = true,
    Description = "Finds objects and their exact outlines with a YOLO segmentation model (an ONNX file - e.g. one trained on a data set of polygons made here).")]
public sealed class YoloSegmentationNode : Node, ITableProducer, IModelFileNode, IFileSource
{
    public const string ImagePort = "image";
    public const string OutputPort = "out";
    public const string ObjectsPort = "objects";
    public const string MaskPort = "mask";
    public const string CountPort = "count";
    public const string TablePort = "table";

    public static readonly IReadOnlyList<string> Columns = ["Class", "Confidence", "X", "Y", "Width", "Height", "Area"];

    public YoloSegmentationNode()
    {
        AddInput(ImagePort, "Image", PortType.Image);
        AddOutput(OutputPort, "Overlay", PortType.Image);
        AddOutput(ObjectsPort, "Objects", PortType.Labels);
        AddOutput(MaskPort, "Mask", PortType.BinaryMask);
        AddOutput(CountPort, "Count", PortType.Number);
        AddOutput(TablePort, "Detections", PortType.Table);
    }

    /// <summary>Full path of the .onnx file. Stored relative to the project in project files (ProjectPaths).</summary>
    [Param("Model", Kind = ParamKind.FilePath, Files = FileKind.OnnxModel,
        Description = "The model: an .onnx file of a YOLO segmentation model (v8-seg, 11-seg, 26-seg) - e.g. by Train model... of a Dataset node with Polygons.")]
    public string? ModelPath { get => _modelPath; set => SetParameter(ref _modelPath, value); }
    private string? _modelPath;

    [Param("Confidence", Min = 0.01, Max = 1, Step = 0.05,
        Description = "Objects the model is less sure about are left out (0..1). Lower = more objects, also wrong ones.")]
    public double Confidence { get => _confidence; set => SetParameter(ref _confidence, value); }
    private double _confidence = 0.25;

    [Param("Overlap", Min = 0.05, Max = 0.95, Step = 0.05,
        Description = "Two boxes of one class that overlap more than this (intersection over union) are one object: the more confident stays.")]
    public double Overlap { get => _overlap; set => SetParameter(ref _overlap, value); }
    private double _overlap = 0.45;

    [Param("Only classes",
        Description = "Class names or numbers separated by commas (e.g. fire, smoke or 0, 2). Empty = every class.")]
    public string? Classes { get => _classes; set => SetParameter(ref _classes, value); }
    private string? _classes;

    public IReadOnlyList<string> GetTableColumns(string outputPortId) => Columns;

    public string? GetFileStamp() => FileStamp.Of(ModelPath);

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        string? path = ModelPath;
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new InvalidOperationException("No model selected: choose an .onnx file in Model.");
        }
        Mat image = inputs.GetImage(ImagePort);

        using OnnxNetworks.Lease lease = OnnxNetworks.Rent(path);
        OnnxModelInfo info = lease.Info;
        YoloDetectorNode.CheckTask(info, "segment");
        IReadOnlySet<int>? keep = YoloDetectorNode.ParseClasses(Classes, info);
        using YoloResult result = YoloDetector.Segment(lease.Net, info, image, Confidence, Overlap, keep);
        IReadOnlyList<DetectedObject> objects = result.Objects;

        YoloDetector.Draw(image, objects, info, outputs.CreateImage(OutputPort));
        Mat labels = outputs.CreateImage(ObjectsPort);
        YoloDetector.Labels(image.Size(), objects, labels);
        Cv2.Compare(labels, Scalar.All(0), outputs.CreateImage(MaskPort), CmpTypes.GT); // every object's pixels: 255
        outputs.SetNumber(CountPort, objects.Count);
        outputs.SetTable(TablePort, new MeasurementTable(Columns, objects
            .Select(d => (IReadOnlyList<double>)[d.Class, d.Confidence, d.Box.X, d.Box.Y, d.Box.Width, d.Box.Height, d.Area]).ToList()));
        outputs.Note = info.ClassNames.Count > 0 ? $"Classes: {string.Join(", ", info.ClassNames)}" : null;
    }
}
