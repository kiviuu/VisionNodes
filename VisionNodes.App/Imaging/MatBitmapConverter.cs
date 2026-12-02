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
    public static WriteableBitmap ToBitmap(Mat source) => ToBitmap(source, reuse: null);

    /// <summary>
    /// Like <see cref="ToBitmap(Mat)"/>, but writes into <paramref name="reuse"/> when it has the same size: no new
    /// bitmap at all. Returns <paramref name="reuse"/> then, otherwise a new bitmap (the caller disposes the unused one).
    /// </summary>
    /// <remarks>
    /// For the live camera preview: a new 1280 x 720 bitmap 30 times per second is 110 MB/s of native memory taken
    /// and given back - the process grows and the garbage collector keeps running to finalize what it can. Writing
    /// into a bitmap that is not on screen any more costs only the copy.
    /// </remarks>
    public static WriteableBitmap ToBitmap(Mat source, WriteableBitmap? reuse)
    {
        ArgumentNullException.ThrowIfNull(source);

        // Avalonia draws 32-bit BGRA. OpenCV images may be gray, BGR, BGRA or non-8-bit
        // (e.g. a label map), so first bring every input to one well-known layout.
        using Mat bgra = ToBgra8(source);
        if (reuse is not null && reuse.PixelSize == new PixelSize(bgra.Width, bgra.Height)
            && reuse.Format == PixelFormat.Bgra8888 && reuse.AlphaFormat == AlphaFormat.Opaque)
        {
            Fill(reuse, bgra);
            return reuse;
        }
        return CreateBitmap(bgra, AlphaFormat.Opaque);
    }

    /// <summary>
    /// A mask (0 / 255) as a see-through orange layer to draw OVER an image: transparent where the mask is 0,
    /// orange at 45 % where it is 255. Shows which part of the image a segmentation selected.
    /// </summary>
    public static WriteableBitmap ToMaskOverlay(Mat mask)
    {
        ArgumentNullException.ThrowIfNull(mask);
        if (mask.Type() != MatType.CV_8UC1)
        {
            throw new ArgumentException($"Expected a CV_8UC1 mask, got {mask.Type()}.", nameof(mask));
        }

        // PREMULTIPLIED alpha (what Skia, Avalonia's renderer, works with internally): every colour channel
        // is already multiplied by the opacity. Orange (255, 140, 0) at 45 % opacity is stored as
        // R = 255 * 0.45, G = 140 * 0.45, B = 0, A = 255 * 0.45 - and a fully transparent pixel is all zeros.
        // So each channel is just "mask * constant": ConvertTo(scale) per channel, then Merge into BGRA.
        const double Opacity = 0.45;
        double[] bgraFactors = [0, 140 * Opacity / 255, 255 * Opacity / 255, Opacity];
        var channels = new Mat[4];
        try
        {
            for (int i = 0; i < channels.Length; i++)
            {
                channels[i] = new Mat();
                mask.ConvertTo(channels[i], MatType.CV_8U, bgraFactors[i]); // saturating: stays within 0..255
            }
            using var bgra = new Mat();
            Cv2.Merge(channels, bgra);
            return CreateBitmap(bgra, AlphaFormat.Premul);
        }
        finally
        {
            foreach (Mat? channel in channels)
            {
                channel?.Dispose();
            }
        }
    }

    /// <summary>
    /// |A - B| as a false-colour map for the comparison window: black = equal, through purple and orange to
    /// bright yellow = the LARGEST difference in this pair. <paramref name="largest"/> says what that is
    /// (in gray levels), so the colours can be read as numbers.
    /// </summary>
    /// <remarks>
    /// Stretched to the largest difference on purpose: the differences between two filter results are often a
    /// few gray levels, invisible in the plain |A - B| image. Colour channels: per pixel the largest one.
    /// </remarks>
    public static WriteableBitmap ToDifferenceMap(Mat a, Mat b, out double largest)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        using Mat left = ToBgr8(a);
        using Mat right = ToBgr8(b);
        using var difference = new Mat();
        Cv2.Absdiff(left, right, difference);

        Mat[] planes = Cv2.Split(difference);
        using var perPixel = new Mat();
        try
        {
            Cv2.Max(planes[0], planes[1], perPixel);
            Cv2.Max(perPixel, planes[2], perPixel);
        }
        finally
        {
            foreach (Mat plane in planes)
            {
                plane.Dispose();
            }
        }

        Cv2.MinMaxLoc(perPixel, out _, out largest);
        using var stretched = new Mat();
        perPixel.ConvertTo(stretched, MatType.CV_8U, largest > 0 ? 255 / largest : 1);
        using var coloured = new Mat();
        Cv2.ApplyColorMap(stretched, coloured, ColormapTypes.Inferno);
        return ToBitmap(coloured);
    }

    /// <summary>A NEW 8-bit BGR copy (gray converted up), so two images can be subtracted channel by channel.</summary>
    private static Mat ToBgr8(Mat source)
    {
        using Mat bgra = ToBgra8(source);
        var bgr = new Mat();
        Cv2.CvtColor(bgra, bgr, ColorConversionCodes.BGRA2BGR);
        return bgr;
    }

    /// <summary>Copies an 8-bit BGRA Mat into a new bitmap.</summary>
    private static WriteableBitmap CreateBitmap(Mat bgra, AlphaFormat alphaFormat)
    {
        // WriteableBitmap = a bitmap whose pixel memory we may fill ourselves.
        // 96 DPI is the "logical pixel = physical pixel" default.
        var bitmap = new WriteableBitmap(
            new PixelSize(bgra.Width, bgra.Height),
            new Vector(96, 96),
            PixelFormat.Bgra8888,
            alphaFormat);
        try
        {
            Fill(bitmap, bgra);
            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    /// <summary>Copies a BGRA image of the bitmap's size into the bitmap's own memory.</summary>
    private static void Fill(WriteableBitmap bitmap, Mat bgra)
    {
        // Lock() gives direct access to the bitmap's memory until the "using" ends (and tells the renderer that
        // the pixels changed, so a reused bitmap is drawn anew).
        using ILockedFramebuffer framebuffer = bitmap.Lock();

        // Trick: instead of copying row by row with unsafe code, wrap Avalonia's memory in
        // a Mat HEADER (no allocation, no copy) and let OpenCV copy into it. The header gets
        // Avalonia's row length (RowBytes), which may be larger than width * 4 because of
        // padding; OpenCV handles such "strided" memory correctly.
        using Mat target = Mat.FromPixelData(bgra.Rows, bgra.Cols, MatType.CV_8UC4, framebuffer.Address, framebuffer.RowBytes);
        bgra.CopyTo(target);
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
