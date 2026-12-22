using System.Globalization;
using OpenCvSharp;
using VisionNodes.Core.Algorithms;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.IO;
using VisionNodes.Core.Model;

namespace VisionNodes.Core.Nodes.Detection;

[Node("detection.yolo", "YOLO detector", Category = "Detection", Experimental = true,
    Description = "Finds objects with a YOLO model (an ONNX file - e.g. one trained on a data set made here): a box, a class and a confidence for each.")]
public sealed class YoloDetectorNode : Node, ITableProducer, IModelFileNode, IFileSource
{
    public const string ImagePort = "image";
    public const string OutputPort = "out";
    public const string ObjectsPort = "objects";
    public const string CountPort = "count";
    public const string TablePort = "table";

    public static readonly IReadOnlyList<string> Columns = ["Class", "Confidence", "X", "Y", "Width", "Height"];

    public YoloDetectorNode()
    {
        AddInput(ImagePort, "Image", PortType.Image);
        AddOutput(OutputPort, "Overlay", PortType.Image);
        AddOutput(ObjectsPort, "Objects", PortType.Labels);
        AddOutput(CountPort, "Count", PortType.Number);
        AddOutput(TablePort, "Detections", PortType.Table);
    }

    /// <summary>Full path of the .onnx file. Stored relative to the project in project files (ProjectPaths).</summary>
    [Param("Model", Kind = ParamKind.FilePath, Files = FileKind.OnnxModel,
        Description = "The model: an .onnx file exported from Ultralytics YOLO (v8, 11, 26) - e.g. by Train model... of a Dataset node.")]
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
        CheckTask(info, "detect", "segment"); // a segmentation model's boxes are fine too
        IReadOnlySet<int>? keep = ParseClasses(Classes, info);
        IReadOnlyList<DetectedObject> detections = YoloDetector.Detect(lease.Net, info, image, Confidence, Overlap, keep);

        YoloDetector.Draw(image, detections, info, outputs.CreateImage(OutputPort));
        YoloDetector.Labels(image.Size(), detections, outputs.CreateImage(ObjectsPort));
        outputs.SetNumber(CountPort, detections.Count);
        outputs.SetTable(TablePort, new MeasurementTable(Columns, detections
            .Select(d => (IReadOnlyList<double>)[d.Class, d.Confidence, d.Box.X, d.Box.Y, d.Box.Width, d.Box.Height]).ToList()));
        outputs.Note = info.ClassNames.Count > 0 ? $"Classes: {string.Join(", ", info.ClassNames)}" : null;
    }

    /// <summary>The model's task (Ultralytics' metadata) must be one of <paramref name="allowed"/>; a file without one passes.</summary>
    public static void CheckTask(OnnxModelInfo info, params string[] allowed)
    {
        if (info.Task is { } task && !allowed.Contains(task))
        {
            string hint = task switch
            {
                "detect" => " Use the YOLO detector for it.",
                "segment" => " Use YOLO segmentation for it (or the YOLO detector for its boxes).",
                "classify" => " Use the YOLO classifier for it.",
                _ => " Detection, segmentation and classification models are supported."
            };
            throw new InvalidOperationException($"This is a '{task}' model.{hint}");
        }
    }

    /// <summary>
    /// "fire, 2" -> the class numbers; null = every class. A name is looked up in the model (any letter case); a
    /// number is taken as it is.
    /// </summary>
    /// <exception cref="InvalidOperationException">A name the model does not know.</exception>
    public static IReadOnlySet<int>? ParseClasses(string? text, OnnxModelInfo info)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }
        var keep = new HashSet<int>();
        foreach (string part in text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int index = Enumerable.Range(0, info.ClassNames.Count)
                .FirstOrDefault(i => string.Equals(info.ClassNames[i], part, StringComparison.OrdinalIgnoreCase), -1);
            if (index < 0 && !int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out index))
            {
                string known = info.ClassNames.Count > 0 ? $" Its classes: {string.Join(", ", info.ClassNames)}." : " It has no class names - use numbers.";
                throw new InvalidOperationException($"Only classes: the model has no class '{part}'.{known}");
            }
            keep.Add(index);
        }
        return keep;
    }
}
