using OpenCvSharp;
using VisionNodes.Core.Algorithms;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.IO;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.Detection;

namespace VisionNodes.Core.Nodes.Analysis;

[Node("analysis.yolo-classifier", "YOLO classifier", Category = "Analysis", Experimental = true,
    Description = "Says what the whole picture shows with a YOLO classification model (an ONNX file - e.g. one trained on a data set made here): a class and a confidence.")]
public sealed class YoloClassifierNode : Node, ITableProducer, IModelFileNode, IFileSource
{
    public const string ImagePort = "image";
    public const string OutputPort = "out";
    public const string ClassPort = "class";
    public const string ConfidencePort = "confidence";
    public const string TablePort = "table";

    /// <summary>The table's rows: the most likely classes, at most this many (Ultralytics' top-5).</summary>
    public const int TopClasses = 5;

    public static readonly IReadOnlyList<string> Columns = ["Class", "Confidence"];

    public YoloClassifierNode()
    {
        AddInput(ImagePort, "Image", PortType.Image);
        AddOutput(OutputPort, "Overlay", PortType.Image);
        AddOutput(ClassPort, "Class", PortType.Number);
        AddOutput(ConfidencePort, "Confidence", PortType.Number);
        AddOutput(TablePort, "Top classes", PortType.Table);
    }

    /// <summary>Full path of the .onnx file. Stored relative to the project in project files (ProjectPaths).</summary>
    [Param("Model", Kind = ParamKind.FilePath, Files = FileKind.OnnxModel,
        Description = "The model: an .onnx file of a YOLO classification model (v8-cls, 11-cls) - e.g. by Train model... of a Dataset node with the Classification format.")]
    public string? ModelPath { get => _modelPath; set => SetParameter(ref _modelPath, value); }
    private string? _modelPath;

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
        YoloDetectorNode.CheckTask(info, "classify");
        IReadOnlyList<ClassScore> scores = YoloClassifier.Classify(lease.Net, info, image);
        if (scores.Count == 0)
        {
            throw new InvalidOperationException("The model gives no classes.");
        }

        YoloClassifier.Draw(image, scores[0], info, outputs.CreateImage(OutputPort));
        outputs.SetNumber(ClassPort, scores[0].Class);
        outputs.SetNumber(ConfidencePort, scores[0].Probability);
        outputs.SetTable(TablePort, new MeasurementTable(Columns, scores.Take(TopClasses)
            .Select(s => (IReadOnlyList<double>)[s.Class, s.Probability]).ToList()));
        outputs.Note = info.ClassNames.Count > 0 ? $"Classes: {string.Join(", ", info.ClassNames)}" : null;
    }
}
