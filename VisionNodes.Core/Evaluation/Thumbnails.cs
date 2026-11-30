using OpenCvSharp;
using VisionNodes.Core.Model;

namespace VisionNodes.Core.Evaluation;

/// <summary>Creates small preview copies of node outputs.</summary>
internal static class Thumbnails
{
    /// <summary>
    /// Returns a NEW Mat whose longer side is at most <paramref name="maxSize"/> pixels.
    /// The caller owns the result. Images that are already small are just cloned.
    /// </summary>
    public static Mat Create(Mat source, PortType type, int maxSize)
    {
        int longerSide = Math.Max(source.Width, source.Height);
        if (longerSide <= maxSize)
        {
            return source.Clone();
        }

        double scale = (double)maxSize / longerSide;
        var size = new Size(
            Math.Max(1, (int)Math.Round(source.Width * scale)),
            Math.Max(1, (int)Math.Round(source.Height * scale)));

        // Interpolation depends on what the pixels MEAN:
        // - Area: each thumbnail pixel is the average of the source pixels it covers.
        //   Best for shrinking photos: no aliasing / moire, unlike Linear, which samples
        //   only 4 source pixels and skips the rest.
        // - Nearest: for label maps. Averaging labels 3 and 5 would give 4, i.e. a
        //   completely different object that does not exist in the image.
        InterpolationFlags interpolation = type == PortType.Labels
            ? InterpolationFlags.Nearest
            : InterpolationFlags.Area;

        var thumbnail = new Mat();
        try
        {
            Cv2.Resize(source, thumbnail, size, 0, 0, interpolation);
            return thumbnail;
        }
        catch
        {
            thumbnail.Dispose(); // not returned yet, so still ours to release
            throw;
        }
    }
}
