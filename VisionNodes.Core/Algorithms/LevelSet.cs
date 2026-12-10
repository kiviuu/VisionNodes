using System.ComponentModel;
using OpenCvSharp;

namespace VisionNodes.Core.Algorithms;

/// <summary>What moves the level set's contour.</summary>
public enum LevelSetModel
{
    [Description("Chan-Vese (active contours without edges): divides the image into two regions, each as uniform as " +
                 "possible - inside and outside. Needs no edges at all: right for blurred, low-contrast or noisy objects. " +
                 "A colour image uses all its channels together.")]
    ChanVese,

    [Description("Geodesic active contour: the contour moves (Balloon: shrinks or grows) and stops where the edges are " +
                 "strong - exactly on them. Needs edges, but not uniform regions. Works on the gray image.")]
    Geodesic
}

/// <summary>Where the level set starts when no Start mask is connected.</summary>
public enum LevelSetStart
{
    [Description("The ellipse inscribed in the box (drawn on the preview with Pick; none drawn = the image minus a 10 % margin).")]
    Box,

    [Description("A checkerboard of small squares over the whole image: Chan-Vese finds every object, wherever it is. " +
                 "Not for the geodesic contour - it needs a start around (or inside) the objects.")]
    Checkerboard
}

/// <summary>The settings of <see cref="LevelSet.Run"/>; the names follow scikit-image's morphological snakes.</summary>
/// <param name="Smoothing">Smoothing steps per iteration (the curvature operator): higher = smoother, rounder outlines.</param>
/// <param name="Lambda1">Chan-Vese: weight of the inside's uniformity.</param>
/// <param name="Lambda2">Chan-Vese: weight of the outside's uniformity.</param>
/// <param name="Balloon">Geodesic: positive grows, negative shrinks the contour where the edges are weak.</param>
/// <param name="EdgeSigma">Geodesic: blur (pixels) before the gradient.</param>
/// <param name="EdgeAlpha">Geodesic: how strongly gradients count as edges (scikit-image's inverse_gaussian_gradient alpha).</param>
/// <param name="Threshold">Geodesic: the balloon acts only where the stopping image is above threshold / |balloon|; 0 = automatic (its 40th percentile).</param>
public sealed record LevelSetSettings(LevelSetModel Model = LevelSetModel.ChanVese, int Iterations = 200, int Smoothing = 1,
    double Lambda1 = 1, double Lambda2 = 1, double Balloon = -1, double EdgeSigma = 2, double EdgeAlpha = 100, double Threshold = 0);

/// <summary>A level set's result.</summary>
/// <param name="Mask">The inside (CV_8UC1, 0 / 255).</param>
/// <param name="StoppingImage">Geodesic: 1 / sqrt(1 + alpha |grad I|) as 0..255 - dark where the edges stop the contour; null for Chan-Vese.</param>
/// <param name="Iterations">Iterations done: fewer than allowed when the contour stopped changing.</param>
public sealed record LevelSetResult(Mat Mask, Mat? StoppingImage, int Iterations) : IDisposable
{
    public void Dispose()
    {
        Mask.Dispose();
        StoppingImage?.Dispose();
    }
}

/// <summary>
/// Level sets the morphological way (Márquez-Neila, Baumela, Álvarez 2014): the contour is the border of a binary
/// region, moved by the PDE's terms replaced with morphology - the image term decides pixel by pixel on the border, the
/// curvature term is a pair of morphological operators. Unlike a snake, the region may split and merge: one start can
/// end as several objects, holes included.
/// </summary>
/// <remarks>
/// <para>
/// Own code: OpenCV has no level sets. Every step is OpenCV's or plain arithmetic - erosions and dilations with the
/// four 3-point line elements, Gaussian blur, central differences - in the order of scikit-image's
/// morphological_chan_vese and morphological_geodesic_active_contour, whose parameter values carry over.
/// </para>
/// <para>
/// Two differences, both for repeatable results: the curvature operator starts with the same of its two compositions
/// at every run (scikit-image keeps one global alternation across calls), and the means of Chan-Vese are exact
/// (sums of whole numbers). It stops early when the region is the same as two iterations before: from then on it only
/// stands still or flips a few pixels between two states. Chan-Vese on a colour image is the vector version (Chan, Sandberg, Vese 2000): the squared
/// differences of the channels add up.
/// </para>
/// </remarks>
public static class LevelSet
{
    /// <summary>The four 3-pixel line elements of the curvature operator: \, |, /, -.</summary>
    private static readonly byte[][] Lines =
    [
        [1, 0, 0, 0, 1, 0, 0, 0, 1],
        [0, 1, 0, 0, 1, 0, 0, 1, 0],
        [0, 0, 1, 0, 1, 0, 1, 0, 0],
        [0, 0, 0, 1, 1, 1, 0, 0, 0]
    ];

    /// <summary>The start region as 0 / 1: a mask's foreground.</summary>
    public static Mat FromMask(Mat mask)
    {
        var start = new Mat();
        Cv2.Threshold(mask, start, 0, 1, ThresholdTypes.Binary);
        return start;
    }

    /// <summary>The filled ellipse inscribed in the box (as 0 / 1), its centre to half a pixel.</summary>
    public static Mat Ellipse(Size size, Rect box)
    {
        var start = new Mat(size, MatType.CV_8UC1, Scalar.All(0));
        // shift 1: coordinates in halves of a pixel - the centre of an even-sized box lies between two pixels.
        Cv2.Ellipse(start, new Point(2 * box.X + box.Width - 1, 2 * box.Y + box.Height - 1),
            new Size(box.Width - 1, box.Height - 1), 0, 0, 360, Scalar.All(1), -1, LineTypes.Link8, 1);
        return start;
    }

    /// <summary>scikit-image's checkerboard_level_set: 1 where (row / size) and (column / size) differ in parity.</summary>
    public static Mat Checkerboard(Size size, int square)
    {
        var start = new Mat(size, MatType.CV_8UC1);
        Span<byte> u = start.AsSpan<byte>();
        for (int y = 0; y < size.Height; y++)
        {
            for (int x = 0; x < size.Width; x++)
            {
                u[y * size.Width + x] = (byte)(((y / square) & 1) ^ ((x / square) & 1));
            }
        }
        return start;
    }

    /// <summary>Runs the level set from <paramref name="start"/> (0 / 1, the image's size) on an 8-bit image (1 or 3 channels).</summary>
    public static LevelSetResult Run(Mat image, Mat start, LevelSetSettings settings, CancellationToken cancellationToken)
    {
        if (image.Depth() != MatType.CV_8U || image.Channels() is not (1 or 3))
        {
            throw new ArgumentException("The image must be 8-bit gray or BGR.", nameof(image));
        }
        MatGuards.RequireType(start, MatType.CV_8UC1, nameof(start));
        if (image.Width < 2 || image.Height < 2)
        {
            throw new ArgumentException("The image is too small for a level set (at least 2 x 2 pixels).", nameof(image));
        }
        if (start.Size() != image.Size())
        {
            throw new ArgumentException("The start and the image differ in size.", nameof(start));
        }
        ArgumentOutOfRangeException.ThrowIfLessThan(settings.Iterations, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(settings.Smoothing);

        Mat u = start.Clone();
        try
        {
            Mat? stopping = null;
            int done = settings.Model == LevelSetModel.ChanVese
                ? ChanVese(image, u, settings, cancellationToken)
                : Geodesic(image, u, settings, out stopping, cancellationToken);
            var mask = new Mat();
            Cv2.Multiply(u, Scalar.All(255), mask);
            return new LevelSetResult(mask, stopping, done);
        }
        finally
        {
            u.Dispose();
        }
    }

    // ---- Chan-Vese ----

    private static int ChanVese(Mat image, Mat u, LevelSetSettings settings, CancellationToken cancellationToken)
    {
        int channels = image.Channels(), width = image.Width, height = image.Height, pixels = width * height;
        Mat continuous = MatGuards.Continuous(image, out Mat? copy);
        using Mat? ownedCopy = copy;
        byte[] values = continuous.AsSpan<byte>().ToArray();
        var inside = new double[channels];
        var outside = new double[channels];
        var band = new bool[pixels];
        var history = new History(pixels);
        int phase = 0;
        for (int iteration = 0; iteration < settings.Iterations; iteration++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Span<byte> us = u.AsSpan<byte>();
            history.Remember(us, iteration);
            Means(values, us, channels, inside, outside);
            Band(us, width, height, band);
            for (int i = 0; i < pixels; i++)
            {
                if (!band[i])
                {
                    continue;
                }
                double toInside = 0, toOutside = 0;
                for (int k = 0; k < channels; k++)
                {
                    double v = values[i * channels + k];
                    double a = v - inside[k], b = v - outside[k];
                    toInside = toInside + a * a;
                    toOutside = toOutside + b * b;
                }
                // Below 0: the pixel resembles the inside more - it joins it; above: it leaves. 0: stays as it is.
                double attachment = settings.Lambda1 * toInside - settings.Lambda2 * toOutside;
                if (attachment < 0)
                {
                    us[i] = 1;
                }
                else if (attachment > 0)
                {
                    us[i] = 0;
                }
            }
            phase = Smooth(u, settings.Smoothing, phase);
            if (history.Repeats(u.AsSpan<byte>(), iteration))
            {
                return iteration + 1;
            }
        }
        return settings.Iterations;
    }

    /// <summary>The mean of every channel inside (u = 1) and outside - exact: sums of whole numbers, then one division.</summary>
    private static void Means(byte[] values, ReadOnlySpan<byte> u, int channels, double[] inside, double[] outside)
    {
        var sumIn = new long[channels];
        var sumOut = new long[channels];
        long countIn = 0, countOut = 0;
        for (int i = 0; i < u.Length; i++)
        {
            bool isIn = u[i] != 0;
            for (int k = 0; k < channels; k++)
            {
                if (isIn)
                {
                    sumIn[k] += values[i * channels + k];
                }
                else
                {
                    sumOut[k] += values[i * channels + k];
                }
            }
            if (isIn)
            {
                countIn++;
            }
            else
            {
                countOut++;
            }
        }
        for (int k = 0; k < channels; k++)
        {
            inside[k] = countIn > 0 ? (double)sumIn[k] / countIn : 0;
            outside[k] = countOut > 0 ? (double)sumOut[k] / countOut : 0;
        }
    }

    /// <summary>
    /// Where NumPy's gradient of u is not 0 along either axis: inside the image u[i+1] differs from u[i-1], on its first
    /// and last row (column) the pixel differs from its one neighbour - the border of the region, both sides of it.
    /// </summary>
    private static void Band(ReadOnlySpan<byte> u, int width, int height, bool[] band)
    {
        for (int y = 0; y < height; y++)
        {
            int up = y == 0 ? 0 : y - 1, down = y == height - 1 ? height - 1 : y + 1;
            for (int x = 0; x < width; x++)
            {
                int left = x == 0 ? 0 : x - 1, right = x == width - 1 ? width - 1 : x + 1;
                band[y * width + x] = u[down * width + x] != u[up * width + x] || u[y * width + right] != u[y * width + left];
            }
        }
    }

    // ---- geodesic ----

    private static int Geodesic(Mat image, Mat u, LevelSetSettings settings, out Mat? stoppingPicture, CancellationToken cancellationToken)
    {
        Mat gray = FrequencyDomain.Gray(image, out Mat? converted);
        using Mat? ownedGray = converted;
        int width = image.Width, height = image.Height, pixels = width * height;
        double[] g = StoppingImage(gray, settings.EdgeSigma, settings.EdgeAlpha);
        stoppingPicture = new Mat(image.Size(), MatType.CV_8UC1);
        Span<byte> picture = stoppingPicture.AsSpan<byte>();
        for (int i = 0; i < pixels; i++)
        {
            picture[i] = (byte)Math.Round(g[i] * 255, MidpointRounding.ToEven); // 0 < g <= 1
        }
        double[] gy = NumpyGradient(g, width, height, alongRows: true);
        double[] gx = NumpyGradient(g, width, height, alongRows: false);

        double threshold = settings.Threshold > 0 ? settings.Threshold : SegmentationOverlap.Percentile(g.Order().ToArray(), 40);
        bool[]? pushed = null;
        if (settings.Balloon != 0)
        {
            double limit = threshold / Math.Abs(settings.Balloon);
            pushed = g.Select(value => value > limit).ToArray();
        }

        using Mat square = Mat.Ones(3, 3, MatType.CV_8UC1);
        using var moved = new Mat();
        var history = new History(pixels);
        int phase = 0;
        for (int iteration = 0; iteration < settings.Iterations; iteration++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            history.Remember(u.AsSpan<byte>(), iteration);
            if (pushed is not null)
            {
                // The balloon: one step of growth (dilation) or shrinking (erosion) - only where the edges are weak.
                if (settings.Balloon > 0)
                {
                    Cv2.Dilate(u, moved, square, borderType: BorderTypes.Constant, borderValue: Scalar.All(0));
                }
                else
                {
                    Cv2.Erode(u, moved, square, borderType: BorderTypes.Constant, borderValue: Scalar.All(0));
                }
                Span<byte> us = u.AsSpan<byte>();
                ReadOnlySpan<byte> ms = moved.AsSpan<byte>();
                for (int i = 0; i < pixels; i++)
                {
                    if (pushed[i])
                    {
                        us[i] = ms[i];
                    }
                }
            }

            // The image term: the region's border moves up the stopping image's slope - towards the edges' valleys.
            {
                Span<byte> us = u.AsSpan<byte>();
                double[] duy = NumpyGradient(us, width, height, alongRows: true);
                double[] dux = NumpyGradient(us, width, height, alongRows: false);
                for (int i = 0; i < pixels; i++)
                {
                    double attachment = 0.0 + gy[i] * duy[i];
                    attachment = attachment + gx[i] * dux[i];
                    if (attachment > 0)
                    {
                        us[i] = 1;
                    }
                    else if (attachment < 0)
                    {
                        us[i] = 0;
                    }
                }
            }
            phase = Smooth(u, settings.Smoothing, phase);
            if (history.Repeats(u.AsSpan<byte>(), iteration))
            {
                return iteration + 1;
            }
        }
        return settings.Iterations;
    }

    /// <summary>scikit-image's inverse_gaussian_gradient on the image in 0..1: 1 / sqrt(1 + alpha |grad (G_sigma * I)|).</summary>
    private static double[] StoppingImage(Mat gray, double sigma, double alpha)
    {
        using var image = new Mat();
        gray.ConvertTo(image, MatType.CV_64F, 1.0 / 255);
        using var smooth = new Mat();
        Cv2.GaussianBlur(image, smooth, new Size(0, 0), sigma, sigma, BorderTypes.Replicate);
        using var dx = new Mat();
        using var dy = new Mat();
        Cv2.Sobel(smooth, dx, MatType.CV_64F, 1, 0, 1, 0.5, 0, BorderTypes.Replicate);
        Cv2.Sobel(smooth, dy, MatType.CV_64F, 0, 1, 1, 0.5, 0, BorderTypes.Replicate);
        ReadOnlySpan<double> xs = dx.AsSpan<double>(), ys = dy.AsSpan<double>();
        var g = new double[xs.Length];
        for (int i = 0; i < g.Length; i++)
        {
            g[i] = 1.0 / Math.Sqrt(1.0 + alpha * Math.Sqrt(xs[i] * xs[i] + ys[i] * ys[i]));
        }
        return g;
    }

    /// <summary>NumPy's gradient along one axis: (f[i+1] - f[i-1]) / 2 inside, f[1] - f[0] and f[n-1] - f[n-2] at the ends.</summary>
    private static double[] NumpyGradient(double[] f, int width, int height, bool alongRows)
    {
        var gradient = new double[f.Length];
        // Along rows (axis 0): the neighbours are a row apart; along columns (axis 1): a pixel apart.
        int count = alongRows ? height : width, stride = alongRows ? width : 1, lines = alongRows ? width : height,
            lineStride = alongRows ? 1 : width;
        for (int line = 0; line < lines; line++)
        {
            int origin = line * lineStride;
            for (int k = 0; k < count; k++)
            {
                int i = origin + k * stride;
                gradient[i] = k == 0 ? f[i + stride] - f[i]
                    : k == count - 1 ? f[i] - f[i - stride]
                    : (f[i + stride] - f[i - stride]) / 2.0;
            }
        }
        return gradient;
    }

    private static double[] NumpyGradient(ReadOnlySpan<byte> f, int width, int height, bool alongRows)
    {
        var values = new double[f.Length];
        for (int i = 0; i < f.Length; i++)
        {
            values[i] = f[i];
        }
        return NumpyGradient(values, width, height, alongRows);
    }

    // ---- shared ----

    /// <summary>
    /// The curvature operator, <paramref name="steps"/> times, alternating its two compositions - SI(IS(u)) first, then
    /// IS(SI(u)) - as scikit-image's cycle does. Returns the phase the next call continues with.
    /// </summary>
    private static int Smooth(Mat u, int steps, int phase)
    {
        for (int step = 0; step < steps; step++, phase ^= 1)
        {
            using Mat once = phase == 0 ? SupInf(u, applyInfSupFirst: true) : InfSup(u, applySupInfFirst: true);
            once.CopyTo(u);
        }
        return phase;
    }

    private static Mat SupInf(Mat u, bool applyInfSupFirst = false)
    {
        using Mat? first = applyInfSupFirst ? InfSup(u) : null;
        return Combine(first ?? u, erode: true);
    }

    private static Mat InfSup(Mat u, bool applySupInfFirst = false)
    {
        using Mat? first = applySupInfFirst ? SupInf(u) : null;
        return Combine(first ?? u, erode: false);
    }

    /// <summary>SI: the largest of the erosions with the four lines; IS: the smallest of the dilations. Outside the image = 0.</summary>
    private static Mat Combine(Mat u, bool erode)
    {
        Mat? result = null;
        foreach (byte[] line in Lines)
        {
            using Mat element = Mat.FromPixelData(3, 3, MatType.CV_8UC1, line);
            var one = new Mat();
            if (erode)
            {
                Cv2.Erode(u, one, element, borderType: BorderTypes.Constant, borderValue: Scalar.All(0));
            }
            else
            {
                Cv2.Dilate(u, one, element, borderType: BorderTypes.Constant, borderValue: Scalar.All(0));
            }
            if (result is null)
            {
                result = one;
                continue;
            }
            if (erode)
            {
                Cv2.Max(result, one, result);
            }
            else
            {
                Cv2.Min(result, one, result);
            }
            one.Dispose();
        }
        return result!;
    }

    /// <summary>
    /// The regions before the last two iterations, to stop when the region is what it was two iterations ago. Two
    /// iterations always do the same (the smoothing alternates its two compositions, so it is back in the same phase),
    /// so from then on the region stands still - or, often, flips a few pixels back and forth between two states (the
    /// two compositions disagree on them): comparing with the previous iteration alone would never stop it.
    /// </summary>
    private sealed class History(int pixels)
    {
        private readonly byte[][] _regions = [new byte[pixels], new byte[pixels]];

        /// <summary>Keeps the region before iteration <paramref name="iteration"/>.</summary>
        public void Remember(ReadOnlySpan<byte> u, int iteration) => u.CopyTo(_regions[iteration % 2]);

        /// <summary>True when the region after <paramref name="iteration"/> is the one from before the iteration before it.</summary>
        public bool Repeats(ReadOnlySpan<byte> u, int iteration) => iteration >= 1 && u.SequenceEqual(_regions[(iteration + 1) % 2]);
    }

    /// <summary>The image with the start's outline in red (unless it is a checkerboard) and the result's in green.</summary>
    public static Mat Overlay(Mat image, Mat? start, Mat mask)
    {
        Mat colour = InputMatching.WithChannels(image, 3, out Mat? converted);
        Mat overlay = converted ?? colour.Clone();
        if (start is not null)
        {
            Cv2.FindContours(start, out Point[][] startContours, out _, RetrievalModes.List, ContourApproximationModes.ApproxNone);
            Cv2.DrawContours(overlay, startContours, -1, new Scalar(0, 0, 255), 1, LineTypes.Link8);
        }
        Cv2.FindContours(mask, out Point[][] contours, out _, RetrievalModes.List, ContourApproximationModes.ApproxNone);
        Cv2.DrawContours(overlay, contours, -1, new Scalar(0, 255, 0), 1, LineTypes.Link8);
        return overlay;
    }
}
