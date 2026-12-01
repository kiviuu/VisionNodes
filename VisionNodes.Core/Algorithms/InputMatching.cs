using OpenCvSharp;

namespace VisionNodes.Core.Algorithms;

/// <summary>
/// Preparing the two inputs of a two-input node (A + B, image + mask) for OpenCV, which requires
/// both operands to have the same size and the same number of channels.
/// </summary>
internal static class InputMatching
{
    /// <summary>
    /// Different sizes are a user error (two photos of different resolution). OpenCV would say
    /// "Sizes of input arguments do not match"; this message names the ports and the sizes.
    /// </summary>
    public static void RequireSameSize(Mat a, string nameA, Mat b, string nameB)
    {
        if (a.Size() != b.Size())
        {
            throw new InvalidOperationException(
                $"'{nameA}' is {a.Width} x {a.Height} but '{nameB}' is {b.Width} x {b.Height}: both must have the same size.");
        }
    }

    /// <summary>
    /// Returns <paramref name="source"/> itself when it already has <paramref name="channels"/> channels,
    /// otherwise a converted copy in <paramref name="converted"/> (the caller disposes it; null if not needed).
    /// Widening - gray -> BGR -> BGRA - loses nothing: a gray pixel g becomes (g, g, g). This matches the
    /// output type rule "the more general of the inputs". The one narrowing case, BGRA -> BGR, only drops
    /// transparency; it is used by nodes that draw on a colour image (overlays, watershed).
    /// </summary>
    public static Mat WithChannels(Mat source, int channels, out Mat? converted)
    {
        int current = source.Channels();
        if (current == channels)
        {
            converted = null;
            return source;
        }

        ColorConversionCodes code = (current, channels) switch
        {
            (1, 3) => ColorConversionCodes.GRAY2BGR,
            (1, 4) => ColorConversionCodes.GRAY2BGRA,
            (3, 4) => ColorConversionCodes.BGR2BGRA,
            (4, 3) => ColorConversionCodes.BGRA2BGR,
            _ => throw new InvalidOperationException($"Cannot convert {current} channels to {channels}.")
        };
        converted = new Mat();
        Cv2.CvtColor(source, converted, code);
        return converted;
    }
}
