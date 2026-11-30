using OpenCvSharp;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;

namespace VisionNodes.Core.Nodes.IO;

/// <summary>Reads an image file from disk.</summary>
[Node("io.load-image", "Load image", Category = "Input/Output", Description = "Reads an image file (PNG, JPEG, BMP, TIFF, ...).")]
public sealed class LoadImageNode : Node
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

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        // Read the property ONCE into a local: if the UI changes it while we run,
        // we still use one consistent value for the whole evaluation.
        string? path = FilePath;
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new InvalidOperationException("No file selected.");
        }

        // Why not Cv2.ImRead(path)? On Windows OpenCV opens files with narrow (ANSI) paths,
        // so a path with Polish letters ("C:\Zdjęcia\próbka.png") silently returns an EMPTY Mat.
        // Reading the bytes with .NET (full Unicode support) and decoding them in memory
        // avoids the problem on every platform.
        byte[] bytes = File.ReadAllBytes(path);

        // AnyColor without AnyDepth: keep gray images single-channel (no pointless 3x memory),
        // convert 16-bit images to 8-bit, drop alpha. The result always fits PortType.Image.
        Mat image = Cv2.ImDecode(bytes, ImreadModes.AnyColor);
        if (image.Empty())
        {
            image.Dispose();
            throw new InvalidDataException($"'{Path.GetFileName(path)}' is not a supported image.");
        }

        // ImDecode creates a new Mat, so ownership is handed over with SetImage.
        outputs.SetImage(OutputPort, image);
    }
}
