namespace VisionNodes.Core.Model;

/// <summary>
/// Kind of data that flows through a port. Drives connection validation in the editor
/// and tells the evaluator what to expect at runtime.
/// </summary>
/// <remarks>
/// The image types describe the MEANING of the data, not only its memory layout:
/// a <see cref="BinaryMask"/> and a <see cref="GrayImage"/> are both single-channel
/// 8-bit images in OpenCV, but only a mask is guaranteed to contain just 0 and 255.
/// That guarantee is what morphology, contours or connected components rely on.
/// </remarks>
public enum PortType
{
    /// <summary>Any image: 1, 3 or 4 channels (CV_8UC1 / CV_8UC3 / CV_8UC4).</summary>
    Image,

    /// <summary>Single-channel 8-bit image with arbitrary intensities (CV_8UC1).</summary>
    GrayImage,

    /// <summary>Single-channel 8-bit image containing only 0 (background) and 255 (foreground).</summary>
    BinaryMask,

    /// <summary>Label map from connected components / watershed: one int per pixel (CV_32SC1).</summary>
    Labels,

    /// <summary>A single scalar value, e.g. an Otsu threshold or an object count.</summary>
    Number,

    /// <summary>
    /// Measurements of many objects: one row per object, one column per feature (MeasurementTable).
    /// New values go at the end, so existing values keep their numbers.
    /// </summary>
    Table
}
