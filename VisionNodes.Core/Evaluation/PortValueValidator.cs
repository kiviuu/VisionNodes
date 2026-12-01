using OpenCvSharp;
using VisionNodes.Core.Model;

namespace VisionNodes.Core.Evaluation;

/// <summary>
/// Runtime check that a value produced by a node really matches its port type.
/// </summary>
/// <remarks>
/// The graph checks types when connecting ports, but only at the level of declarations.
/// This catches bugs inside node implementations, e.g. a "Grayscale" node that forgets
/// the conversion and outputs a 3-channel image. Without the check the error would
/// surface several nodes later as a confusing OpenCV exception.
/// </remarks>
internal static class PortValueValidator
{
    /// <summary>Returns null when valid, otherwise a description of the problem.</summary>
    public static string? Validate(PortType type, object value)
    {
        if (type == PortType.Number)
        {
            return value is double number && double.IsFinite(number)
                ? null
                : "expected a finite number";
        }
        if (type == PortType.Table)
        {
            return value is MeasurementTable ? null : $"expected a table, got {value.GetType().Name}";
        }

        if (value is not Mat mat)
        {
            return $"expected an image, got {value.GetType().Name}";
        }
        if (mat.IsDisposed || mat.Empty())
        {
            return "image is empty";
        }

        MatType matType = mat.Type();
        return type switch
        {
            PortType.Image when mat.Depth() == MatType.CV_8U && mat.Channels() is 1 or 3 or 4 => null,
            PortType.Image => $"expected 8-bit image with 1, 3 or 4 channels, got {matType}",

            // A real BinaryMask check would scan every pixel for values other than 0/255.
            // Too expensive to do on every evaluation, so only the layout is verified.
            PortType.GrayImage or PortType.BinaryMask when matType == MatType.CV_8UC1 => null,
            PortType.GrayImage or PortType.BinaryMask => $"expected CV_8UC1, got {matType}",

            PortType.Labels when matType == MatType.CV_32SC1 => null,
            PortType.Labels => $"expected CV_32SC1, got {matType}",

            _ => $"unsupported port type {type}"
        };
    }
}
