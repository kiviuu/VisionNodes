using System.ComponentModel;
using OpenCvSharp;
using VisionNodes.Core.Algorithms;

namespace VisionNodes.Core.IO;

/// <summary>How an image with 16 bits per value (microscopy, thermal, scientific TIFF / PNG) becomes the app's 8 bits.</summary>
public enum DeepImageConversion
{
    [Description("The darkest 0.5 % of the values become black, the brightest 0.5 % white, the rest in between - each image " +
                 "on its own. Right for dark images that use only a small part of the 16-bit range (fluorescence, thermal).")]
    Stretch,

    [Description("The darkest value becomes black, the brightest white - each image on its own. One very bright pixel " +
                 "makes the rest dark.")]
    FullRange,

    [Description("Divided by 256, rounded down (OpenCV's own way): images keep their brightness relative to each other, but an image " +
                 "that uses only the low values becomes nearly black.")]
    Divide
}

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
    /// Reads an image as 8-bit gray or BGR: gray images stay single-channel (no pointless 3x memory), alpha is
    /// dropped, and a 16-bit image becomes 8-bit as <paramref name="deep"/> says.
    /// </summary>
    /// <remarks>
    /// Why a choice for 16 bits: OpenCV's own conversion divides by 256. A fluorescence image whose values stay below
    /// 4000 (of 65535) then has only about 16 gray levels left - nearly black, and thresholds have little to work with.
    /// Stretching uses the levels the image really has. Other depths (float TIFF) keep OpenCV's own conversion.
    /// </remarks>
    /// <exception cref="FileNotFoundException">The file does not exist.</exception>
    /// <exception cref="InvalidDataException">The file is not an image OpenCV can decode.</exception>
    public static Mat Load(string path, DeepImageConversion deep = DeepImageConversion.Stretch)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        // Retried while another program holds the file for a moment (an antivirus scanning a file just written).
        byte[] bytes = FileRetry.Run(() => File.ReadAllBytes(path));

        // AnyDepth: a 16-bit image as it is, so that it can be converted here.
        Mat image = Cv2.ImDecode(bytes, ImreadModes.AnyColor | ImreadModes.AnyDepth);
        if (image.Empty())
        {
            image.Dispose();
            throw new InvalidDataException($"'{Path.GetFileName(path)}' is not a supported image.");
        }
        if (image.Depth() == MatType.CV_8U)
        {
            return image;
        }
        using (image)
        {
            if (image.Depth() == MatType.CV_16U && deep != DeepImageConversion.Divide && To8Bit(image, deep) is { } converted)
            {
                return converted;
            }
        }
        // OpenCV's own conversion: decoded again without AnyDepth (16 bits divided by 256, floats saturated).
        return Cv2.ImDecode(bytes, ImreadModes.AnyColor);
    }

    /// <summary>
    /// A 16-bit image stretched to 8 bits between two values of its own (all channels together, so the colours keep
    /// their balance); null when the image has one value only (nothing to stretch).
    /// </summary>
    /// <remarks>
    /// The SAME steps as the exported Python script's _read_image (golden-tested): a count of every value, the k-th
    /// smallest value with k = floor(p x (n - 1)) - no interpolation - and OpenCV's addWeighted for the scaling and
    /// rounding, so both give identical pixels.
    /// </remarks>
    internal static Mat? To8Bit(Mat image, DeepImageConversion deep)
    {
        // Every value of every channel in one row (a decoded image is continuous, so this is only another view of it).
        using Mat values = image.Reshape(1, 1);
        values.GetArray(out ushort[] data);
        var counts = new long[65536];
        ushort darkest = ushort.MaxValue, brightest = 0;
        foreach (ushort value in data)
        {
            counts[value]++;
            darkest = Math.Min(darkest, value);
            brightest = Math.Max(brightest, value);
        }
        double low = darkest, high = brightest;
        if (deep == DeepImageConversion.Stretch)
        {
            double stretchLow = Percentile(counts, data.LongLength, 0.005), stretchHigh = Percentile(counts, data.LongLength, 0.995);
            if (stretchHigh > stretchLow)
            {
                (low, high) = (stretchLow, stretchHigh);
            }
        }
        if (high <= low)
        {
            return null;
        }
        double alpha = 255.0 / (high - low);
        var result = new Mat();
        Cv2.AddWeighted(image, alpha, image, 0, -low * alpha, result, MatType.CV_8U);
        return result;
    }

    /// <summary>The k-th smallest value (k = floor(share x (n - 1)), counted from 0) from the count of every value.</summary>
    private static double Percentile(long[] counts, long total, double share)
    {
        long wanted = (long)Math.Floor(share * (total - 1)) + 1; // how many values up to and including it
        long seen = 0;
        for (int value = 0; value < counts.Length; value++)
        {
            seen += counts[value];
            if (seen >= wanted)
            {
                return value;
            }
        }
        return counts.Length - 1;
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
            FileRetry.Run(() => File.WriteAllBytes(path, bytes)); // the previous version may still be being scanned
        }
        finally
        {
            colored?.Dispose();
        }
    }
}
