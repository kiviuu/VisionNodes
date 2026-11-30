using OpenCvSharp;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;

namespace VisionNodes.Core.Nodes.Conversion;

/// <summary>Converts any image to a single-channel gray image.</summary>
[Node("convert.grayscale", "Grayscale", Category = "Conversion", Description = "Converts a color image to gray (BT.601 luma).")]
public sealed class GrayscaleNode : Node
{
    public const string InputPort = "in";
    public const string OutputPort = "out";

    public GrayscaleNode()
    {
        AddInput(InputPort, "Image", PortType.Image);
        AddOutput(OutputPort, "Gray", PortType.GrayImage);
    }

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        Mat source = inputs.GetImage(InputPort);
        Mat gray = outputs.CreateImage(OutputPort);

        // OpenCV stores color images as BGR (not RGB) - a historical convention.
        // Gray = 0.299 R + 0.587 G + 0.114 B (ITU-R BT.601 luma weights).
        switch (source.Channels())
        {
            case 1:
                // Already gray: copy, because the input is borrowed and cannot be our output.
                source.CopyTo(gray);
                break;
            case 3:
                Cv2.CvtColor(source, gray, ColorConversionCodes.BGR2GRAY);
                break;
            case 4:
                Cv2.CvtColor(source, gray, ColorConversionCodes.BGRA2GRAY);
                break;
            default:
                throw new InvalidOperationException($"Unsupported number of channels: {source.Channels()}.");
        }
    }
}
