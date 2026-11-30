using OpenCvSharp;

namespace VisionNodes.Core.Algorithms;

/// <summary>
/// Turns a label map (CV_32SC1, one object id per pixel) into a colour image where every object
/// gets its own clearly different colour. Used by the "Colorize labels" node and by the UI preview.
/// </summary>
/// <remarks>
/// <para>Label conventions (OpenCV): 0 = background (black), 1..N = objects, -1 = watershed boundary (white).</para>
/// <para>
/// Colours: hue = fractional part of (label x 0.618...), the golden-ratio conjugate. Consecutive
/// labels then jump to hues far apart around the colour wheel, so neighbouring objects (which
/// usually have consecutive labels) never get similar colours - unlike a plain "label / N" gradient.
/// </para>
/// </remarks>
public static class LabelColors
{
    private const double GoldenRatioConjugate = 0.618033988749895;
    private static readonly Vec3b Background = new(0, 0, 0);
    private static readonly Vec3b Boundary = new(255, 255, 255);

    /// <summary>Fills <paramref name="destination"/> with a BGR (CV_8UC3) visualisation of <paramref name="labels"/>.</summary>
    public static void Colorize(Mat labels, Mat destination)
    {
        MatGuards.RequireType(labels, MatType.CV_32SC1, nameof(labels));

        Mat source = MatGuards.Continuous(labels, out Mat? copy);
        try
        {
            // One colour per label, computed once: a pixel loop then only does an array lookup
            // instead of an HSV -> RGB conversion for each of millions of pixels.
            Cv2.MinMaxLoc(source, out double _, out double maxLabel);
            var palette = new Vec3b[Math.Max((int)maxLabel, 0) + 1];
            for (int label = 0; label < palette.Length; label++)
            {
                palette[label] = ColorOf(label);
            }

            // Create allocates (rows x cols x 3 bytes) unless destination already has that shape.
            // A freshly allocated Mat is continuous, so AsSpan below is safe.
            destination.Create(source.Rows, source.Cols, MatType.CV_8UC3);

            ReadOnlySpan<int> ids = source.AsSpan<int>();
            Span<Vec3b> pixels = destination.AsSpan<Vec3b>(); // Vec3b = 3 bytes (B, G, R) = one pixel
            for (int i = 0; i < ids.Length; i++)
            {
                int id = ids[i];
                pixels[i] = id < 0 ? Boundary : palette[id];
            }
        }
        finally
        {
            copy?.Dispose();
        }
    }

    /// <summary>Deterministic colour of one label (same label -> same colour, on every run).</summary>
    public static Vec3b ColorOf(int label)
    {
        if (label == 0)
        {
            return Background;
        }
        if (label < 0)
        {
            return Boundary;
        }
        double hue = label * GoldenRatioConjugate % 1.0;
        return FromHsv(hue, saturation: 0.65, value: 0.95);
    }

    /// <summary>HSV (all in 0..1) to BGR bytes - the standard six-sector formula.</summary>
    private static Vec3b FromHsv(double hue, double saturation, double value)
    {
        double h = hue * 6;               // which of the 6 sectors of the colour wheel
        int sector = (int)h % 6;
        double f = h - Math.Floor(h);     // position inside the sector
        double p = value * (1 - saturation);
        double q = value * (1 - f * saturation);
        double t = value * (1 - (1 - f) * saturation);

        (double r, double g, double b) = sector switch
        {
            0 => (value, t, p),
            1 => (q, value, p),
            2 => (p, value, t),
            3 => (p, q, value),
            4 => (t, p, value),
            _ => (value, p, q)
        };
        return new Vec3b((byte)(b * 255), (byte)(g * 255), (byte)(r * 255)); // OpenCV order: B, G, R
    }
}
