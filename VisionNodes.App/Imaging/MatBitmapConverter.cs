using System;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using OpenCvSharp;
using VisionNodes.Core.Algorithms;

namespace VisionNodes.App.Imaging;

/// <summary>
/// Converts OpenCV images (Mat) into Avalonia bitmaps that an Image control can display.
/// </summary>
/// <remarks>
/// This is the only place where the two worlds meet: Core knows nothing about Avalonia,
/// Avalonia knows nothing about OpenCV. The result is an independent copy, so the Mat may be
/// disposed right after the call.
/// </remarks>
public static class MatBitmapConverter
{
    public static WriteableBitmap ToBitmap(Mat source)
    {
        ArgumentNullException.ThrowIfNull(source);

        // Avalonia draws 32-bit BGRA. OpenCV images may be gray, BGR, BGRA or non-8-bit
        // (e.g. a label map), so first bring every input to one well-known layout.
        using Mat bgra = ToBgra8(source);

        // WriteableBitmap = a bitmap whose pixel memory we may fill ourselves.
        // 96 DPI is the "logical pixel = physical pixel" default.
        var bitmap = new WriteableBitmap(
            new PixelSize(bgra.Width, bgra.Height),
            new Vector(96, 96),
            PixelFormat.Bgra8888,
            AlphaFormat.Opaque);
        try
        {
            // Lock() gives direct access to the bitmap's memory until the "using" ends.
            using ILockedFramebuffer framebuffer = bitmap.Lock();

            // Trick: instead of copying row by row with unsafe code, wrap Avalonia's memory in
            // a Mat HEADER (no allocation, no copy) and let OpenCV copy into it. The header gets
            // Avalonia's row length (RowBytes), which may be larger than width * 4 because of
            // padding; OpenCV handles such "strided" memory correctly.
            using Mat target = Mat.FromPixelData(bgra.Rows, bgra.Cols, MatType.CV_8UC4, framebuffer.Address, framebuffer.RowBytes);
            bgra.CopyTo(target);
            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    /// <summary>Returns a NEW 8-bit BGRA Mat (the caller disposes it).</summary>
    private static Mat ToBgra8(Mat source)
    {
        var result = new Mat();
        try
        {
            if (source.Depth() == MatType.CV_8U)
            {
                ConvertChannels(source, result);
                return result;
            }

            // A label map: one colour per object - the same function the "Colorize labels" node
            // uses, so the preview and a saved visualisation look identical.
            if (source.Type() == MatType.CV_32SC1)
            {
                using var colored = new Mat();
                LabelColors.Colorize(source, colored);
                ConvertChannels(colored, result);
                return result;
            }

            // Any other non-8-bit image: stretch the value range to 0..255 so that something visible appears.
            using var scaled = new Mat();
            Cv2.Normalize(source, scaled, 0, 255, NormTypes.MinMax, (int)MatType.CV_8U);
            ConvertChannels(scaled, result);
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    private static void ConvertChannels(Mat source8, Mat destination)
    {
        switch (source8.Channels())
        {
            case 1: Cv2.CvtColor(source8, destination, ColorConversionCodes.GRAY2BGRA); break;
            case 3: Cv2.CvtColor(source8, destination, ColorConversionCodes.BGR2BGRA); break;
            case 4: source8.CopyTo(destination); break;
            default: throw new NotSupportedException($"Cannot display an image with {source8.Channels()} channels.");
        }
    }
}
