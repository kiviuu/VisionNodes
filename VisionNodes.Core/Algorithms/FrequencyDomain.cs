using System.ComponentModel;
using OpenCvSharp;

namespace VisionNodes.Core.Algorithms;

/// <summary>Which frequencies a frequency filter lets through.</summary>
public enum FrequencyPass
{
    [Description("Keeps the slow changes (smooth areas), removes fine detail and noise: a blur.")]
    LowPass,

    [Description("Keeps the fast changes (edges, fine detail, noise), removes smooth areas.")]
    HighPass,

    [Description("Keeps only a ring of frequencies around Cutoff, Bandwidth wide.")]
    BandPass,

    [Description("Removes a ring of frequencies around Cutoff, Bandwidth wide (e.g. a regular pattern).")]
    BandStop
}

/// <summary>The profile of a frequency filter's edge.</summary>
public enum FilterShape
{
    [Description("A sharp cut: all or nothing. Simple, but rings (ripples around edges) - the Gibbs effect.")]
    Ideal,

    [Description("A soft bell curve: no ringing at all.")]
    Gaussian,

    [Description("Between the two: Order sets how sharp the edge is (1 = soft, 10 = almost ideal).")]
    Butterworth
}

/// <summary>How the filtered (real-valued) image becomes 8 bits.</summary>
public enum ResultScaling
{
    [Description("Clip for low-pass and band-stop, Stretch for high-pass and band-pass - what each needs.")]
    Auto,

    [Description("Values below 0 become 0, above 255 become 255. Right for low-pass and band-stop: the brightness stays.")]
    Clip,

    [Description("The darkest value becomes 0, the brightest 255. Needed for high-pass and band-pass: their result is around 0, half of it negative.")]
    Stretch
}

/// <summary>
/// Filtering in the frequency domain (the Fourier transform), as in Gonzalez &amp; Woods: the image's spectrum is
/// multiplied by a transfer function H(u, v) and transformed back.
/// </summary>
/// <remarks>
/// <para>
/// Coordinates: H is built CENTRED - the zero frequency (the image's mean) in the middle, like the spectrum shown to
/// the user - and moved to OpenCV's layout (zero frequency in the top-left corner) only for the multiplication.
/// The centre is (cols / 2, rows / 2) in integer division, exactly where numpy's fftshift puts it, so the exported
/// script (np.fft.fftshift / ifftshift) uses the same pixels.
/// </para>
/// <para>
/// No padding to an "optimal" DFT size: the spectrum keeps the image's size, so a point clicked on it (notch filter)
/// is a pixel of the same image. OpenCV's DFT handles any size, only some (large primes) more slowly.
/// </para>
/// <para>
/// Every step is an OpenCV call or plain double arithmetic, mirrored one to one in the exported script
/// (PythonHelpers: _frequency_*), so both compute the same pixels.
/// </para>
/// </remarks>
public static class FrequencyDomain
{
    /// <summary>The gray version of an image (one channel: itself). The caller disposes <paramref name="converted"/>.</summary>
    public static Mat Gray(Mat image, out Mat? converted)
    {
        converted = null;
        if (image.Channels() == 1)
        {
            return image;
        }
        converted = new Mat();
        Cv2.CvtColor(image, converted, image.Channels() == 4 ? ColorConversionCodes.BGRA2GRAY : ColorConversionCodes.BGR2GRAY);
        return converted;
    }

    /// <summary>The complex spectrum (CV_32FC2, zero frequency top-left) of one 8-bit channel.</summary>
    public static Mat Spectrum(Mat channel)
    {
        using var real = new Mat();
        channel.ConvertTo(real, MatType.CV_32F);
        var spectrum = new Mat();
        Cv2.Dft(real, spectrum, DftFlags.ComplexOutput);
        return spectrum;
    }

    /// <summary>
    /// The spectrum as a picture: centred, log(1 + |F|) stretched to 0..255. Without the logarithm only the zero
    /// frequency would be visible - it is thousands of times larger than the rest.
    /// </summary>
    public static void MagnitudeImage(Mat spectrum, Mat result, bool logarithmic = true)
    {
        Cv2.Split(spectrum, out Mat[] parts);
        using var magnitude = new Mat();
        try
        {
            Cv2.Magnitude(parts[0], parts[1], magnitude);
        }
        finally
        {
            foreach (Mat part in parts)
            {
                part.Dispose();
            }
        }
        if (logarithmic)
        {
            Cv2.Add(magnitude, Scalar.All(1), magnitude);
            Cv2.Log(magnitude, magnitude);
        }
        else
        {
            // Linear: scaled to the strongest frequency EXCEPT the zero one (the mean, top-left before the shift),
            // which is clipped to white. Scaled to the mean itself, everything else would be black.
            float mean = magnitude.At<float>(0, 0);
            magnitude.Set(0, 0, 0f);
            Cv2.MinMaxLoc(magnitude, out double _, out double strongest);
            magnitude.Set(0, 0, mean);
            Cv2.Min(magnitude, strongest, magnitude);
        }
        using Mat centred = Shift(magnitude, inverse: false);
        Cv2.Normalize(centred, result, 0, 255, NormTypes.MinMax, (int)MatType.CV_8U);
    }

    /// <summary>The phase, centred: 0..2 pi as 0..255. Where the structures are; the magnitude says how strong.</summary>
    public static void PhaseImage(Mat spectrum, Mat result)
    {
        Cv2.Split(spectrum, out Mat[] parts);
        using var phase = new Mat();
        try
        {
            Cv2.Phase(parts[0], parts[1], phase);
        }
        finally
        {
            foreach (Mat part in parts)
            {
                part.Dispose();
            }
        }
        using Mat centred = Shift(phase, inverse: false);
        centred.ConvertTo(result, MatType.CV_8U, 255 / (2 * Math.PI));
    }

    /// <summary>
    /// Moves the zero frequency between the corner and the centre - numpy's fftshift (inverse: ifftshift). A cyclic
    /// shift by (cols / 2, rows / 2); for odd sizes the two directions differ by one pixel, hence "inverse".
    /// </summary>
    public static Mat Shift(Mat source, bool inverse)
    {
        int dx = source.Cols / 2, dy = source.Rows / 2;
        if (inverse)
        {
            dx = source.Cols - dx;
            dy = source.Rows - dy;
        }
        var result = new Mat(source.Size(), source.Type());
        // Four blocks: what is shifted past the right / bottom edge comes back on the left / top.
        foreach ((int sx, int width, int tx) in new[] { (0, source.Cols - dx, dx), (source.Cols - dx, dx, 0) })
        {
            foreach ((int sy, int height, int ty) in new[] { (0, source.Rows - dy, dy), (source.Rows - dy, dy, 0) })
            {
                if (width == 0 || height == 0)
                {
                    continue;
                }
                using var from = new Mat(source, new Rect(sx, sy, width, height));
                using var to = new Mat(result, new Rect(tx, ty, width, height));
                from.CopyTo(to);
            }
        }
        return result;
    }

    /// <summary>
    /// The transfer function of a low / high / band filter, CENTRED, as CV_32F (0..1). D = distance from the centre
    /// in spectrum pixels, D0 = <paramref name="cutoff"/>, W = <paramref name="bandwidth"/>, n = <paramref name="order"/>
    /// (Gonzalez &amp; Woods, 4th ed., ch. 4.8 - 4.10).
    /// </summary>
    public static Mat Transfer(Size size, FrequencyPass pass, FilterShape shape, double cutoff, double bandwidth, int order)
    {
        var transfer = new Mat(size, MatType.CV_32F);
        int cx = size.Width / 2, cy = size.Height / 2;
        bool band = pass is FrequencyPass.BandPass or FrequencyPass.BandStop;
        bool inverted = pass is FrequencyPass.HighPass or FrequencyPass.BandPass;
        // All values first, then ONE copy into the Mat (a Row(y) per line would create a Mat object per line).
        var values = new float[size.Width * size.Height];
        for (int y = 0; y < size.Height; y++)
        {
            for (int x = 0; x < size.Width; x++)
            {
                double d = Math.Sqrt((double)(x - cx) * (x - cx) + (double)(y - cy) * (y - cy));
                // Low-pass / band-STOP is the base form; high-pass / band-pass is 1 minus it.
                double h = band ? BandStop(d, shape, cutoff, bandwidth, order) : LowPass(d, shape, cutoff, order);
                values[y * size.Width + x] = (float)(inverted ? 1 - h : h);
            }
        }
        transfer.SetArray(values);
        return transfer;
    }

    /// <summary>
    /// A notch-reject filter, CENTRED, as CV_32F: a high-pass "hole" of radius <paramref name="radius"/> at every
    /// point AND at its mirror image through the centre. A real image's spectrum is symmetric (conjugate), so every
    /// peak has a twin; removing only one of the two would leave a complex result.
    /// </summary>
    public static Mat Notch(Size size, IReadOnlyList<(int X, int Y)> points, FilterShape shape, double radius, int order)
    {
        var transfer = new Mat(size, MatType.CV_32F);
        int cx = size.Width / 2, cy = size.Height / 2;
        var values = new float[size.Width * size.Height];
        for (int y = 0; y < size.Height; y++)
        {
            for (int x = 0; x < size.Width; x++)
            {
                double h = 1;
                foreach ((int px, int py) in points)
                {
                    double d = Math.Sqrt((double)(x - px) * (x - px) + (double)(y - py) * (y - py));
                    double mirror = Math.Sqrt((double)(x - (2 * cx - px)) * (x - (2 * cx - px)) +
                                              (double)(y - (2 * cy - py)) * (y - (2 * cy - py)));
                    h *= (1 - LowPass(d, shape, radius, order)) * (1 - LowPass(mirror, shape, radius, order));
                }
                values[y * size.Width + x] = (float)h;
            }
        }
        transfer.SetArray(values);
        return transfer;
    }

    private static double LowPass(double d, FilterShape shape, double cutoff, int order) => shape switch
    {
        FilterShape.Ideal => d <= cutoff ? 1 : 0,
        FilterShape.Gaussian => Math.Exp(-(d * d) / (2 * cutoff * cutoff)),
        _ => 1 / (1 + Math.Pow(d / cutoff, 2 * order))
    };

    private static double BandStop(double d, FilterShape shape, double cutoff, double bandwidth, int order)
    {
        switch (shape)
        {
            case FilterShape.Ideal:
                return d >= cutoff - bandwidth / 2 && d <= cutoff + bandwidth / 2 ? 0 : 1;
            case FilterShape.Gaussian:
            {
                // At the centre (d = 0) the fraction is -infinity: squared infinity, exp(-inf) = 0, H = 1 - as the formula's limit.
                double q = (d * d - cutoff * cutoff) / (d * bandwidth);
                return 1 - Math.Exp(-(q * q));
            }
            default:
            {
                // On the ring itself (d = D0) the fraction is +-infinity: H = 0, again the limit.
                double q = d * bandwidth / (d * d - cutoff * cutoff);
                return 1 / (1 + Math.Pow(q, 2 * order));
            }
        }
    }

    /// <summary>
    /// Multiplies the spectrum of every channel by the CENTRED transfer function and transforms back. Returns the
    /// filtered channels as CV_32F (values may be negative or above 255 - see <see cref="ResultScaling"/>).
    /// </summary>
    public static Mat[] Apply(Mat image, Mat centredTransfer)
    {
        using Mat transfer = Shift(centredTransfer, inverse: true);
        using var complexTransfer = new Mat();
        Cv2.Merge([transfer, transfer], complexTransfer); // the same real factor for the real and the imaginary part
        Cv2.Split(image, out Mat[] channels);
        var filtered = new Mat[channels.Length];
        try
        {
            for (int i = 0; i < channels.Length; i++)
            {
                using Mat spectrum = Spectrum(channels[i]);
                Cv2.Multiply(spectrum, complexTransfer, spectrum);
                filtered[i] = new Mat();
                Cv2.Idft(spectrum, filtered[i], DftFlags.Scale | DftFlags.RealOutput);
            }
            return filtered;
        }
        catch
        {
            foreach (Mat mat in filtered.OfType<Mat>())
            {
                mat.Dispose();
            }
            throw;
        }
        finally
        {
            foreach (Mat channel in channels)
            {
                channel.Dispose();
            }
        }
    }

    /// <summary>The filtered channels as one 8-bit image (they are disposed).</summary>
    public static void ToImage(Mat[] filtered, ResultScaling scaling, Mat result)
    {
        try
        {
            using var merged = new Mat();
            Cv2.Merge(filtered, merged);
            if (scaling == ResultScaling.Stretch)
            {
                Cv2.Normalize(merged, result, 0, 255, NormTypes.MinMax, (int)MatType.CV_8U);
            }
            else
            {
                merged.ConvertTo(result, MatType.CV_8U); // rounds, values outside 0..255 are clipped
            }
        }
        finally
        {
            foreach (Mat mat in filtered)
            {
                mat.Dispose();
            }
        }
    }

    /// <summary>
    /// What the filter leaves of the (gray) image's spectrum, as a picture - the same view as the FFT spectrum
    /// node, with the removed frequencies dark.
    /// </summary>
    public static void FilteredSpectrumImage(Mat image, Mat centredTransfer, Mat result)
    {
        // No "using" on gray itself: for a gray input it IS the borrowed input image.
        Mat gray = Gray(image, out Mat? converted);
        using Mat? ownedGray = converted;
        using Mat spectrum = Spectrum(gray);
        using Mat transfer = Shift(centredTransfer, inverse: true);
        using var complexTransfer = new Mat();
        Cv2.Merge([transfer, transfer], complexTransfer);
        Cv2.Multiply(spectrum, complexTransfer, spectrum);
        MagnitudeImage(spectrum, result);
    }
}
