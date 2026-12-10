using System.ComponentModel;
using OpenCvSharp;

namespace VisionNodes.Core.Algorithms;

/// <summary>What pulls the contour towards the object (the external force of the snake).</summary>
public enum SnakeForce
{
    [Description("Kass, Witkin, Terzopoulos: the snake climbs the image energy - edges (Edge weight) and brightness (Line " +
                 "weight). Reaches only a few pixels around an edge: start close to the object.")]
    Edge,

    [Description("Gradient Vector Flow (Xu, Prince): the edge forces are spread into the whole image by diffusion, so " +
                 "the snake is drawn in from further away and into concave parts (a U shape). Slower.")]
    GradientVectorFlow
}

/// <summary>The settings of <see cref="ActiveContour.Run"/>; the names follow scikit-image's active_contour.</summary>
/// <param name="Alpha">Elasticity: the snake's resistance to stretching - it shrinks like a rubber band.</param>
/// <param name="Beta">Rigidity: the resistance to bending - it stays smooth.</param>
/// <param name="Gamma">The time step's inverse: larger = smaller, slower, steadier moves.</param>
/// <param name="LineWeight">Attraction to brightness: positive = to bright, negative = to dark areas.</param>
/// <param name="EdgeWeight">Attraction to edges.</param>
/// <param name="Balloon">An extra push along the normal: positive inflates, negative deflates (Cohen's balloon).</param>
/// <param name="Sigma">The Gaussian blur of the image first: a wider reach, less exact edges.</param>
/// <param name="MaxMove">Pixels a point may move in one iteration at most.</param>
/// <param name="Convergence">Stops when no point moved more than this (pixels) compared to one of the last 10 iterations.</param>
/// <param name="GvfMu">GVF: how strongly the field is smoothed (0.25 at most, for a stable diffusion).</param>
/// <param name="GvfIterations">GVF: diffusion steps - how far the field reaches.</param>
public sealed record SnakeSettings(double Alpha = 0.01, double Beta = 0.1, double Gamma = 0.01, double LineWeight = 0,
    double EdgeWeight = 1, double Balloon = 0, double Sigma = 3, double MaxMove = 1, int Iterations = 2500,
    double Convergence = 0.1, SnakeForce Force = SnakeForce.Edge, double GvfMu = 0.2, int GvfIterations = 80);

/// <summary>A snake's result: where it started, where it ended, how long it took, and the field that moved it.</summary>
/// <param name="ForceX">The external force, x component (CV_64FC1, per pixel).</param>
/// <param name="Energy">What the force comes from, for the picture: the image energy (Edge) or the edge map (GVF).</param>
public sealed class SnakeResult(Point2d[] start, Point2d[] final, int iterations, Mat forceX, Mat forceY, Mat energy) : IDisposable
{
    public Point2d[] Start { get; } = start;

    public Point2d[] Final { get; } = final;

    /// <summary>Iterations done: fewer than allowed when it converged.</summary>
    public int Iterations { get; } = iterations;

    public Mat ForceX { get; } = forceX;

    public Mat ForceY { get; } = forceY;

    public Mat Energy { get; } = energy;

    public void Dispose()
    {
        ForceX.Dispose();
        ForceY.Dispose();
        Energy.Dispose();
    }
}

/// <summary>
/// The parametric active contour ("snake") of Kass, Witkin and Terzopoulos: a closed curve of points that settles where
/// its internal energy (stretching, bending) and the image energy (edges, brightness) balance - plus two classic
/// extensions, the balloon force (Cohen) and Gradient Vector Flow (Xu and Prince).
/// </summary>
/// <remarks>
/// <para>
/// Own code: OpenCV has no snake any more (cvSnakeImage was removed with the C API in OpenCV 3). Every image operation is
/// OpenCV's (blur, Sobel, Laplacian, the matrix inverse and product); only the per-point bookkeeping is here.
/// </para>
/// <para>
/// The scheme is scikit-image's active_contour: the internal energy is a cyclic pentadiagonal matrix A (alpha, beta),
/// inverted once; every iteration solves (A + gamma I) x' = gamma x + f(x) - semi-implicit, so stiff snakes stay stable
/// - and moves each point by at most MaxMove (tanh), with scikit-image's convergence test over the last 10 iterations.
/// The image energy is scikit-image's too (w_line I + w_edge sobel(I), on the image scaled to 0..1), so its parameter
/// values carry over. The one difference: the force is sampled bilinearly from central differences of that energy,
/// where scikit-image fits a quadratic spline - results agree to about a pixel (a test compares them).
/// </para>
/// <para>
/// Everything is deterministic and the exported script computes it with the same OpenCV calls and the same
/// element-wise formulas (golden-tested).
/// </para>
/// </remarks>
public static class ActiveContour
{
    /// <summary>How many recent positions the convergence test compares with (scikit-image's convergence_order).</summary>
    private const int History = 10;

    /// <summary>The ellipse inscribed in a box (pixel columns X..X+W-1, rows Y..Y+H-1), as <paramref name="count"/> points.</summary>
    public static Point2d[] Ellipse(Rect box, int count)
    {
        double cx = box.X + (box.Width - 1) / 2.0, cy = box.Y + (box.Height - 1) / 2.0;
        double rx = (box.Width - 1) / 2.0, ry = (box.Height - 1) / 2.0;
        var points = new Point2d[count];
        for (int k = 0; k < count; k++)
        {
            double angle = 2 * Math.PI * k / count;
            points[k] = new Point2d(cx + rx * Math.Cos(angle), cy + ry * Math.Sin(angle));
        }
        return points;
    }

    /// <summary>
    /// The outline of the largest object of a mask (outer contour, holes ignored), as <paramref name="count"/> points
    /// evenly spaced along it.
    /// </summary>
    /// <exception cref="InvalidOperationException">The mask is empty, or its largest object is a single pixel.</exception>
    public static Point2d[] FromMask(Mat mask, int count)
    {
        Cv2.FindContours(mask, out Point[][] contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxNone);
        if (contours.Length == 0)
        {
            throw new InvalidOperationException("The start mask is empty: there is no object to start from.");
        }
        int largest = 0;
        for (int i = 1; i < contours.Length; i++)
        {
            if (Cv2.ContourArea(contours[i]) > Cv2.ContourArea(contours[largest]))
            {
                largest = i;
            }
        }
        return Resample(contours[largest], count);
    }

    /// <summary><paramref name="count"/> points evenly spaced along a closed polygon (by arc length).</summary>
    internal static Point2d[] Resample(Point[] polygon, int count)
    {
        int m = polygon.Length;
        var cumulative = new double[m + 1]; // cumulative[k] = length up to polygon[k]; cumulative[m] = the whole outline
        for (int k = 0; k < m; k++)
        {
            Point a = polygon[k], b = polygon[(k + 1) % m];
            double dx = b.X - a.X, dy = b.Y - a.Y;
            cumulative[k + 1] = cumulative[k] + Math.Sqrt(dx * dx + dy * dy);
        }
        double total = cumulative[m];
        if (total <= 0)
        {
            throw new InvalidOperationException("The start object is a single pixel: it has no outline to start from.");
        }
        var points = new Point2d[count];
        int segment = 0;
        for (int k = 0; k < count; k++)
        {
            double t = total * k / count;
            while (segment + 1 < m && cumulative[segment + 1] <= t)
            {
                segment++; // the last segment whose start is at or before t (numpy: searchsorted(..., side="right") - 1)
            }
            Point a = polygon[segment], b = polygon[(segment + 1) % m];
            double length = cumulative[segment + 1] - cumulative[segment];
            double fraction = length > 0 ? (t - cumulative[segment]) / length : 0;
            points[k] = new Point2d(a.X + (b.X - a.X) * fraction, a.Y + (b.Y - a.Y) * fraction);
        }
        return points;
    }

    /// <summary>Runs the snake from <paramref name="start"/> on a gray 8-bit image.</summary>
    /// <exception cref="ArgumentException">Fewer than 8 points, an image smaller than 2 x 2, or settings outside their sense.</exception>
    public static SnakeResult Run(Mat gray, Point2d[] start, SnakeSettings settings, CancellationToken cancellationToken)
    {
        MatGuards.RequireType(gray, MatType.CV_8UC1, nameof(gray));
        if (gray.Width < 2 || gray.Height < 2)
        {
            throw new ArgumentException("The image is too small for a snake (at least 2 x 2 pixels).", nameof(gray));
        }
        if (start.Length < 8)
        {
            throw new ArgumentException("A snake needs at least 8 points.", nameof(start));
        }
        if (settings.Gamma <= 0 || settings.MaxMove <= 0 || settings.Iterations < 1 || settings.Alpha < 0 || settings.Beta < 0)
        {
            throw new ArgumentException("Gamma and the largest move must be above 0, alpha and beta not below 0, iterations at least 1.");
        }

        (Mat forceX, Mat forceY, Mat energy) = Forces(gray, settings, cancellationToken);
        try
        {
            using Mat inverse = InternalInverse(start.Length, settings);
            Point2d[] final = Evolve(start, forceX, forceY, inverse, settings, out int iterations, cancellationToken);
            return new SnakeResult(start, final, iterations, forceX, forceY, energy);
        }
        catch
        {
            forceX.Dispose();
            forceY.Dispose();
            energy.Dispose();
            throw;
        }
    }

    /// <summary>
    /// The external force per pixel and the energy it comes from. Edge: the gradient of w_line I + w_edge |sobel I|.
    /// GVF: the direction of the edge map's gradient diffused into the image, at the strength of the strongest edge
    /// (w_edge), plus w_line times the brightness gradient.
    /// </summary>
    internal static (Mat ForceX, Mat ForceY, Mat Energy) Forces(Mat gray, SnakeSettings settings, CancellationToken cancellationToken)
    {
        using var image = new Mat();
        gray.ConvertTo(image, MatType.CV_64F, 1.0 / 255); // scikit-image's img_as_float: its parameter values carry over
        using var smooth = new Mat();
        if (settings.Sigma > 0)
        {
            // Replicate = scikit-image's gaussian (mode "nearest"); kernel radius 4 sigma for a double image, as its truncate=4.
            Cv2.GaussianBlur(image, smooth, new Size(0, 0), settings.Sigma, settings.Sigma, BorderTypes.Replicate);
        }
        else
        {
            image.CopyTo(smooth);
        }

        // scikit-image's sobel: kernels divided by 4 (scale 0.25), mode "reflect", magnitude sqrt((h^2 + v^2) / 2).
        using Mat edge = SobelMagnitude(smooth);
        if (settings.Force == SnakeForce.Edge)
        {
            var energy = new Mat();
            Cv2.AddWeighted(smooth, settings.LineWeight, edge, settings.EdgeWeight, 0, energy);
            return (Gradient(energy, 1, 0), Gradient(energy, 0, 1), energy);
        }

        // Gradient Vector Flow: the edge map f in 0..1, its gradient as the start, then u += mu lap(u) - |grad f|^2 (u - f_x).
        Cv2.MinMaxLoc(edge, out _, out double top);
        var map = new Mat();
        Cv2.Multiply(edge, Scalar.All(top > 0 ? 1 / top : 0), map);
        using Mat fx = Gradient(map, 1, 0), fy = Gradient(map, 0, 1);
        double[] gx = Values(fx), gy = Values(fy);
        var strength = new double[gx.Length];
        for (int i = 0; i < strength.Length; i++)
        {
            strength[i] = gx[i] * gx[i] + gy[i] * gy[i];
        }
        using Mat u = fx.Clone(), v = fy.Clone();
        using var laplacian = new Mat();
        for (int step = 0; step < settings.GvfIterations; step++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Diffuse(u, gx, strength, settings.GvfMu, laplacian);
            Diffuse(v, gy, strength, settings.GvfMu, laplacian);
        }
        // Its DIRECTION, at the strength of the strongest edge (as Xu and Prince's own snake uses it): the raw field fades
        // quickly away from the edges, so the curve would crawl - normalized, it pulls as hard 50 pixels away as at an edge.
        double strongest = 0;
        foreach (double s in strength)
        {
            strongest = Math.Max(strongest, Math.Sqrt(s));
        }
        using Mat lineX = Gradient(smooth, 1, 0), lineY = Gradient(smooth, 0, 1);
        (Mat forceX, Mat forceY) = Combine(u, v, lineX, lineY, strongest, settings);
        return (forceX, forceY, map);
    }

    /// <summary>One GVF step of one component, in place: c = c + (mu lap(c) - strength (c - start)).</summary>
    private static void Diffuse(Mat component, double[] start, double[] strength, double mu, Mat laplacian)
    {
        // ksize 1: the 4-neighbour Laplacian [0 1 0; 1 -4 1; 0 1 0]; replicate = no flow across the border.
        Cv2.Laplacian(component, laplacian, MatType.CV_64F, 1, 1, 0, BorderTypes.Replicate);
        Span<double> c = component.AsSpan<double>();
        ReadOnlySpan<double> lap = laplacian.AsSpan<double>();
        for (int i = 0; i < c.Length; i++)
        {
            c[i] = c[i] + (mu * lap[i] - strength[i] * (c[i] - start[i]));
        }
    }

    /// <summary>
    /// w_edge times the GVF's direction at the strength <paramref name="strongest"/> (0 where the field is 0), plus w_line
    /// times the brightness gradient.
    /// </summary>
    private static (Mat X, Mat Y) Combine(Mat u, Mat v, Mat lineX, Mat lineY, double strongest, SnakeSettings settings)
    {
        var forceX = new Mat(u.Size(), MatType.CV_64FC1);
        var forceY = new Mat(u.Size(), MatType.CV_64FC1);
        Span<double> fx = forceX.AsSpan<double>(), fy = forceY.AsSpan<double>();
        ReadOnlySpan<double> us = u.AsSpan<double>(), vs = v.AsSpan<double>(), lx = lineX.AsSpan<double>(), ly = lineY.AsSpan<double>();
        double weight = settings.EdgeWeight * strongest;
        for (int i = 0; i < fx.Length; i++)
        {
            double magnitude = Math.Sqrt(us[i] * us[i] + vs[i] * vs[i]);
            fx[i] = (magnitude > 0 ? weight * us[i] / magnitude : 0) + settings.LineWeight * lx[i];
            fy[i] = (magnitude > 0 ? weight * vs[i] / magnitude : 0) + settings.LineWeight * ly[i];
        }
        return (forceX, forceY);
    }

    private static Mat SobelMagnitude(Mat image)
    {
        using var h = new Mat();
        using var v = new Mat();
        Cv2.Sobel(image, h, MatType.CV_64F, 1, 0, 3, 0.25, 0, BorderTypes.Reflect);
        Cv2.Sobel(image, v, MatType.CV_64F, 0, 1, 3, 0.25, 0, BorderTypes.Reflect);
        var magnitude = new Mat(image.Size(), MatType.CV_64FC1);
        Span<double> m = magnitude.AsSpan<double>();
        ReadOnlySpan<double> hs = h.AsSpan<double>(), vs = v.AsSpan<double>();
        for (int i = 0; i < m.Length; i++)
        {
            m[i] = Math.Sqrt((hs[i] * hs[i] + vs[i] * vs[i]) * 0.5);
        }
        return magnitude;
    }

    /// <summary>The central difference (f[i+1] - f[i-1]) / 2 along x or y; at the border the pixel itself is repeated.</summary>
    private static Mat Gradient(Mat field, int dx, int dy)
    {
        var gradient = new Mat();
        Cv2.Sobel(field, gradient, MatType.CV_64F, dx, dy, 1, 0.5, 0, BorderTypes.Replicate);
        return gradient;
    }

    private static double[] Values(Mat continuous) => continuous.AsSpan<double>().ToArray();

    /// <summary>
    /// (A + gamma I)^-1 for n points: A = -alpha D2 + beta D4 on a closed curve (D2, D4 = the second and fourth
    /// differences, cyclic). Built entry by entry the way scikit-image adds up its rolled identity matrices.
    /// </summary>
    internal static Mat InternalInverse(int n, SnakeSettings settings)
    {
        using var matrix = new Mat(n, n, MatType.CV_64FC1, Scalar.All(0));
        // Per offset k (column = row + k, cyclic): the coefficient of D2 and of D4.
        (int Offset, double Second, double Fourth)[] stencil = [(-2, 0, 1), (-1, 1, -4), (0, -2, 6), (1, 1, -4), (2, 0, 1)];
        Span<double> m = matrix.AsSpan<double>(); // a new Mat: continuous, row by row
        for (int row = 0; row < n; row++)
        {
            foreach ((int offset, double second, double fourth) in stencil)
            {
                int column = ((row + offset) % n + n) % n;
                m[row * n + column] += -settings.Alpha * second + settings.Beta * fourth;
            }
            m[row * n + row] += settings.Gamma;
        }
        var inverse = new Mat();
        if (Cv2.Invert(matrix, inverse, DecompTypes.LU) == 0)
        {
            inverse.Dispose();
            throw new InvalidOperationException("The snake's matrix cannot be inverted: raise gamma.");
        }
        return inverse;
    }

    private static Point2d[] Evolve(Point2d[] start, Mat forceX, Mat forceY, Mat inverse, SnakeSettings settings,
        out int iterations, CancellationToken cancellationToken)
    {
        int n = start.Length, width = forceX.Width, height = forceX.Height;
        double[] fxField = Values(forceX), fyField = Values(forceY);
        var x = new double[n];
        var y = new double[n];
        for (int i = 0; i < n; i++)
        {
            x[i] = Math.Clamp(start[i].X, 0, width - 1);
            y[i] = Math.Clamp(start[i].Y, 0, height - 1);
        }
        var savedX = new double[History, n];
        var savedY = new double[History, n];
        using var right = new Mat(n, 2, MatType.CV_64FC1); // per point: gamma x + fx, gamma y + fy
        using var solved = new Mat();
        using var none = new Mat(); // gemm's third matrix: not used (beta 0)
        var nx = new double[n];
        var ny = new double[n];

        iterations = settings.Iterations;
        for (int i = 0; i < settings.Iterations; i++)
        {
            if ((i & 63) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }
            if (settings.Balloon != 0)
            {
                Normals(x, y, nx, ny);
            }
            Span<double> r = right.AsSpan<double>();
            for (int p = 0; p < n; p++)
            {
                double fx = Sample(fxField, width, height, x[p], y[p]);
                double fy = Sample(fyField, width, height, x[p], y[p]);
                if (settings.Balloon != 0)
                {
                    fx = fx + settings.Balloon * nx[p];
                    fy = fy + settings.Balloon * ny[p];
                }
                r[2 * p] = settings.Gamma * x[p] + fx;
                r[2 * p + 1] = settings.Gamma * y[p] + fy;
            }
            Cv2.Gemm(inverse, right, 1, none, 0, solved);
            ReadOnlySpan<double> s = solved.AsSpan<double>();
            for (int p = 0; p < n; p++)
            {
                // Each point moves towards the solution, by at most MaxMove (tanh: smoothly capped), and stays on the image.
                x[p] = Math.Clamp(x[p] + settings.MaxMove * Math.Tanh(s[2 * p] - x[p]), 0, width - 1);
                y[p] = Math.Clamp(y[p] + settings.MaxMove * Math.Tanh(s[2 * p + 1] - y[p]), 0, height - 1);
            }

            // Converged when the snake is (within Convergence) where it was in one of the last 10 iterations - comparing
            // with several catches oscillation between two positions too. As scikit-image: 10 saved, then 1 compared.
            int j = i % (History + 1);
            if (j < History)
            {
                for (int p = 0; p < n; p++)
                {
                    savedX[j, p] = x[p];
                    savedY[j, p] = y[p];
                }
            }
            else if (SmallestChange(savedX, savedY, x, y) < settings.Convergence)
            {
                iterations = i + 1;
                break;
            }
        }
        var final = new Point2d[n];
        for (int p = 0; p < n; p++)
        {
            final[p] = new Point2d(x[p], y[p]);
        }
        return final;
    }

    /// <summary>min over the saved positions of: max over the points of |dx| + |dy|.</summary>
    private static double SmallestChange(double[,] savedX, double[,] savedY, double[] x, double[] y)
    {
        double smallest = double.PositiveInfinity;
        for (int k = 0; k < History; k++)
        {
            double largest = 0;
            for (int p = 0; p < x.Length; p++)
            {
                largest = Math.Max(largest, Math.Abs(savedX[k, p] - x[p]) + Math.Abs(savedY[k, p] - y[p]));
            }
            smallest = Math.Min(smallest, largest);
        }
        return smallest;
    }

    /// <summary>
    /// The unit normal at every point (perpendicular to the chord between its neighbours), turned so that it points
    /// away from the centre: the balloon inflates whichever way round the points go.
    /// </summary>
    private static void Normals(double[] x, double[] y, double[] nx, double[] ny)
    {
        int n = x.Length;
        double cx = 0, cy = 0;
        for (int p = 0; p < n; p++)
        {
            cx += x[p];
            cy += y[p];
        }
        cx /= n;
        cy /= n;
        double outward = 0;
        for (int p = 0; p < n; p++)
        {
            double tx = x[(p + 1) % n] - x[(p - 1 + n) % n], ty = y[(p + 1) % n] - y[(p - 1 + n) % n];
            double length = Math.Sqrt(tx * tx + ty * ty);
            nx[p] = length > 0 ? ty / length : 0;
            ny[p] = length > 0 ? -tx / length : 0;
            outward += nx[p] * (x[p] - cx) + ny[p] * (y[p] - cy);
        }
        if (outward < 0)
        {
            for (int p = 0; p < n; p++)
            {
                nx[p] = -nx[p];
                ny[p] = -ny[p];
            }
        }
    }

    /// <summary>The field at (x, y), bilinear between the four pixels around it (x, y already inside the image).</summary>
    internal static double Sample(double[] field, int width, int height, double x, double y)
    {
        int x0 = Math.Min((int)Math.Floor(x), width - 2), y0 = Math.Min((int)Math.Floor(y), height - 2);
        double tx = x - x0, ty = y - y0;
        int i = y0 * width + x0;
        return (field[i] * (1 - tx) + field[i + 1] * tx) * (1 - ty) + (field[i + width] * (1 - tx) + field[i + width + 1] * tx) * ty;
    }

    // ---- pictures ----

    /// <summary>The points in OpenCV's fixed point (1/16 pixel) for drawing with shift 4 - rounded half to even, as NumPy.</summary>
    public static Point[] FixedPoint(Point2d[] points) =>
        points.Select(p => new Point((int)Math.Round(p.X * 16), (int)Math.Round(p.Y * 16))).ToArray();

    /// <summary>The inside of the closed contour as a mask (0 / 255), to sub-pixel precision.</summary>
    public static Mat Fill(Point2d[] contour, Size size)
    {
        var mask = new Mat(size, MatType.CV_8UC1, Scalar.All(0));
        Cv2.FillPoly(mask, [FixedPoint(contour)], Scalar.All(255), LineTypes.Link8, 4);
        return mask;
    }

    /// <summary>The image (as colour) with the start in red and the result in green.</summary>
    public static Mat Overlay(Mat image, Point2d[] start, Point2d[] final)
    {
        Mat colour = InputMatching.WithChannels(image, 3, out Mat? converted);
        Mat overlay = converted ?? colour.Clone();
        Cv2.Polylines(overlay, [FixedPoint(start)], true, new Scalar(0, 0, 255), 1, LineTypes.AntiAlias, 4);
        Cv2.Polylines(overlay, [FixedPoint(final)], true, new Scalar(0, 255, 0), 1, LineTypes.AntiAlias, 4);
        return overlay;
    }

    /// <summary>
    /// The force field as a picture: the energy it comes from in gray (bright = high), and an arrow every few pixels in
    /// the direction the force pushes, its length relative to the strongest one.
    /// </summary>
    public static Mat ForcePicture(SnakeResult result)
    {
        using var gray = new Mat();
        Cv2.Normalize(result.Energy, gray, 0, 255, NormTypes.MinMax, (int)MatType.CV_8U);
        var picture = new Mat();
        Cv2.CvtColor(gray, picture, ColorConversionCodes.GRAY2BGR);
        int width = picture.Width, height = picture.Height;
        int step = Math.Max(4, Math.Min(width, height) / 20);
        double[] fx = Values(result.ForceX), fy = Values(result.ForceY);
        double strongest = 0;
        for (int y = step / 2; y < height; y += step)
        {
            for (int x = step / 2; x < width; x += step)
            {
                int i = y * width + x;
                strongest = Math.Max(strongest, Math.Sqrt(fx[i] * fx[i] + fy[i] * fy[i]));
            }
        }
        if (strongest <= 0)
        {
            return picture; // no force anywhere (a flat image): nothing to draw
        }
        double scale = 0.8 * step / strongest;
        for (int y = step / 2; y < height; y += step)
        {
            for (int x = step / 2; x < width; x += step)
            {
                int i = y * width + x;
                double ex = fx[i] * scale, ey = fy[i] * scale;
                if (Math.Sqrt(ex * ex + ey * ey) < 1)
                {
                    continue; // shorter than a pixel: an arrow would be a dot
                }
                var from = new Point(x * 16, y * 16);
                var to = new Point((int)Math.Round((x + ex) * 16), (int)Math.Round((y + ey) * 16));
                Cv2.ArrowedLine(picture, from, to, new Scalar(0, 140, 255), 1, LineTypes.AntiAlias, 4, 0.3);
            }
        }
        return picture;
    }
}
