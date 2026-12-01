using OpenCvSharp;
using VisionNodes.Core.Model;

namespace VisionNodes.App.Imaging;

/// <summary>Describes the value of one pixel of an image as text for the preview's status line.</summary>
public static class PixelInspector
{
    /// <param name="image">The full-resolution image (not the displayed bitmap: that one is always BGRA).</param>
    /// <param name="type">The port type the image came from, so a mask pixel can say "object" / "background".</param>
    public static string Describe(Mat image, int x, int y, PortType? type)
    {
        // At<T>(row, column): ROW first, i.e. (y, x) - the matrix convention, the opposite of (x, y).
        MatType matType = image.Type();

        if (matType == MatType.CV_8UC1)
        {
            byte value = image.At<byte>(y, x);
            return type == PortType.BinaryMask
                ? $"{value} ({(value == 0 ? "background" : "object")})"
                : value.ToString();
        }
        if (matType == MatType.CV_8UC3)
        {
            // Stored as B, G, R (OpenCV's order); shown as R, G, B like every other program does.
            Vec3b c = image.At<Vec3b>(y, x);
            return $"R {c.Item2}  G {c.Item1}  B {c.Item0}";
        }
        if (matType == MatType.CV_8UC4)
        {
            Vec4b c = image.At<Vec4b>(y, x);
            return $"R {c.Item2}  G {c.Item1}  B {c.Item0}  A {c.Item3}";
        }
        if (matType == MatType.CV_32SC1)
        {
            int label = image.At<int>(y, x);
            return label switch
            {
                0 => "label 0 (background)",
                -1 => "-1 (watershed border)",
                _ => $"label {label}"
            };
        }
        return $"({matType})"; // a format the app does not produce today
    }
}
