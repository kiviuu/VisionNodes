using OpenCvSharp;
using VisionNodes.Core.Algorithms;

namespace VisionNodes.Core.IO;

/// <summary>Reading and writing image files - used by "Load image", the editor's export and (later) batch.</summary>
/// <remarks>
/// Why not Cv2.ImRead / Cv2.ImWrite? On Windows OpenCV opens files with narrow (ANSI) paths, so a path
/// with Polish letters ("C:\Zdjęcia\próbka.png") silently fails. Here .NET does the file I/O (full
/// Unicode support) and OpenCV only encodes/decodes bytes in memory (ImEncode / ImDecode).
/// </remarks>
public static class ImageFile
{
    /// <summary>Extensions that can be written (and are read from folders). The extension selects the format.</summary>
    public static IReadOnlyList<string> SupportedExtensions { get; } =
        [".png", ".jpg", ".jpeg", ".bmp", ".tif", ".tiff", ".webp"];

    /// <summary>
    /// True when the path has one of the <see cref="SupportedExtensions"/> ("photo.JPG" counts: case is ignored).
    /// Only the name is checked, not the content.
    /// </summary>
    public static bool HasImageExtension(string path) =>
        SupportedExtensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    /// <summary>
    /// Reads an image as 8-bit gray or BGR. AnyColor without AnyDepth: gray images stay single-channel
    /// (no pointless 3x memory), 16-bit images become 8-bit, alpha is dropped.
    /// </summary>
    /// <exception cref="FileNotFoundException">The file does not exist.</exception>
    /// <exception cref="InvalidDataException">The file is not an image OpenCV can decode.</exception>
    public static Mat Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        byte[] bytes = File.ReadAllBytes(path);

        Mat image = Cv2.ImDecode(bytes, ImreadModes.AnyColor);
        if (image.Empty())
        {
            image.Dispose();
            throw new InvalidDataException($"'{Path.GetFileName(path)}' is not a supported image.");
        }
        return image;
    }

    /// <summary>
    /// Writes an image; the format follows the file extension. A label map (CV_32SC1) cannot be stored
    /// in PNG/JPEG as numbers, so it is written as its colour visualisation (as shown in the editor).
    /// </summary>
    /// <param name="jpegQuality">1-100, used only for .jpg/.jpeg.</param>
    /// <exception cref="NotSupportedException">Unknown extension.</exception>
    /// <exception cref="InvalidOperationException">OpenCV could not encode this image in that format.</exception>
    public static void Save(Mat image, string path, int jpegQuality = 95)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        string extension = Path.GetExtension(path).ToLowerInvariant();
        if (!SupportedExtensions.Contains(extension))
        {
            throw new NotSupportedException(
                $"Cannot save '{extension}' files. Use one of: {string.Join(", ", SupportedExtensions)}.");
        }

        Mat? colored = null;
        try
        {
            Mat toWrite = image;
            if (image.Type() == MatType.CV_32SC1)
            {
                colored = new Mat();
                LabelColors.Colorize(image, colored);
                toWrite = colored;
            }

            // Encoder parameters are (flag, value) pairs; JPEG quality is the only one used here.
            int[] parameters = extension is ".jpg" or ".jpeg"
                ? [(int)ImwriteFlags.JpegQuality, Math.Clamp(jpegQuality, 1, 100)]
                : [];
            if (!Cv2.ImEncode(extension, toWrite, out byte[] bytes, parameters))
            {
                throw new InvalidOperationException($"OpenCV could not encode the image as '{extension}'.");
            }
            File.WriteAllBytes(path, bytes);
        }
        finally
        {
            colored?.Dispose();
        }
    }
}
