using VisionNodes.Core.Evaluation;
using VisionNodes.Core.IO;
using VisionNodes.Core.Model;

namespace VisionNodes.Core.Nodes.IO;

/// <summary>Reads an image file from disk.</summary>
[Node("io.load-image", "Load image", Category = "Input/Output", Description = "Reads an image file (PNG, JPEG, BMP, TIFF, ...).")]
public sealed class LoadImageNode : Node, IFileSource
{
    public const string OutputPort = "out";

    public LoadImageNode()
    {
        AddOutput(OutputPort, "Image", PortType.Image);
    }

    /// <summary>Full path of the image file. Stored relative to the project in project files (ProjectPaths).</summary>
    [Param("File", Kind = ParamKind.FilePath)]
    public string? FilePath
    {
        get => _filePath;
        set => SetParameter(ref _filePath, value);
    }
    private string? _filePath;

    [Param("16-bit images",
        Description = "How an image with 16 bits per value (microscopy, thermal TIFF / PNG) becomes 8 bits. 8-bit images are not changed.")]
    public DeepImageConversion DeepImages
    {
        get => _deepImages;
        set => SetParameter(ref _deepImages, value);
    }
    private DeepImageConversion _deepImages = DeepImageConversion.Stretch;

    public string? GetFileStamp() => FileStamp.Of(FilePath);

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        // Read the property ONCE into a local: if the UI changes it while we run,
        // we still use one consistent value for the whole evaluation.
        string? path = FilePath;
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new InvalidOperationException("No file selected.");
        }

        // ImageFile.Load: Unicode-safe reading (see there why not Cv2.ImRead). It creates a new Mat,
        // so ownership is handed over with SetImage.
        outputs.SetImage(OutputPort, ImageFile.Load(path, DeepImages));
    }
}
