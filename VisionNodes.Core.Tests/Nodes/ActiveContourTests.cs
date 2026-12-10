using System.Globalization;
using OpenCvSharp;
using VisionNodes.Core.Algorithms;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.IO;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.Segmentation;
using VisionNodes.Core.Tests.Export;

namespace VisionNodes.Core.Tests.Nodes;

/// <summary>The snake: its start, where it settles, the balloon, GVF, the node - and scikit-image's active_contour as the reference.</summary>
public sealed class ActiveContourTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "visionnodes-snake", Guid.NewGuid().ToString("N"));

    public ActiveContourTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
            // Temporary files: left for the system's cleanup.
        }
    }

    /// <summary>The notebook's image: a white disc (radius 45) on black, 200 x 200.</summary>
    private static Mat Disc(int radius = 45)
    {
        var image = new Mat(200, 200, MatType.CV_8UC1, Scalar.All(0));
        Cv2.Circle(image, new Point(100, 100), radius, Scalar.All(255), -1);
        return image;
    }

    private static (double Mean, double Spread) Radii(Point2d[] points, double cx = 100, double cy = 100)
    {
        double[] radii = points.Select(p => Math.Sqrt((p.X - cx) * (p.X - cx) + (p.Y - cy) * (p.Y - cy))).ToArray();
        double mean = radii.Average();
        return (mean, Math.Sqrt(radii.Average(r => (r - mean) * (r - mean))));
    }

    private static Point2d[] Circle(double cx, double cy, double radius, int count) =>
        ActiveContour.Ellipse(new Rect((int)(cx - radius), (int)(cy - radius), (int)(2 * radius + 1), (int)(2 * radius + 1)), count);

    // ---- the start ----

    [Fact]
    public void TheEllipse_FillsTheBox()
    {
        Point2d[] points = ActiveContour.Ellipse(new Rect(10, 20, 41, 21), 4);

        // Centre (30, 30), radii 20 and 10: right, bottom, left, top.
        Assert.Equal(new Point2d(50, 30), points[0]);
        Assert.Equal(30, points[1].X, 9);
        Assert.Equal(40, points[1].Y, 9);
        Assert.Equal(10, points[2].X, 9);
        Assert.Equal(20, points[3].Y, 9);
    }

    [Fact]
    public void AMaskStart_IsTheLargestObjectsOutline_EvenlySpaced()
    {
        using var mask = new Mat(60, 60, MatType.CV_8UC1, Scalar.All(0));
        mask[new Rect(5, 5, 3, 3)].SetTo(Scalar.All(255));      // small: ignored
        mask[new Rect(20, 20, 11, 11)].SetTo(Scalar.All(255));   // its outline: 40 pixels around
        mask[new Rect(24, 24, 3, 3)].SetTo(Scalar.All(0));       // a hole: ignored

        Point2d[] points = ActiveContour.FromMask(mask, 20);

        Assert.All(points, p => Assert.True(p.X is >= 20 and <= 30 && p.Y is >= 20 and <= 30 &&
                                            (p.X is 20 or 30 || p.Y is 20 or 30), $"{p} is not on the outline"));
        for (int i = 0; i < points.Length; i++)
        {
            Point2d a = points[i], b = points[(i + 1) % points.Length];
            Assert.Equal(2, Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y), 9); // 40 / 20 along the outline (corners: 1 + 1)
        }
    }

    [Fact]
    public void AnEmptyStartMask_IsAnError()
    {
        using var empty = new Mat(20, 20, MatType.CV_8UC1, Scalar.All(0));
        using var dot = new Mat(20, 20, MatType.CV_8UC1, Scalar.All(0));
        dot.Set(5, 5, (byte)255);

        Assert.Contains("empty", Assert.Throws<InvalidOperationException>(() => ActiveContour.FromMask(empty, 50)).Message);
        Assert.Contains("single pixel", Assert.Throws<InvalidOperationException>(() => ActiveContour.FromMask(dot, 50)).Message);
    }

    // ---- where it settles ----

    [Fact]
    public void FromAroundADisc_ItSettlesOnTheEdge_ARoundCurve()
    {
        using Mat image = Disc();
        // The notebook's first cell: start radius 55, alpha 0.015, beta 10, gamma 0.001, w_edge 1, sigma 2.
        var settings = new SnakeSettings(Alpha: 0.015, Beta: 10, Gamma: 0.001, Sigma: 2);

        using SnakeResult result = ActiveContour.Run(image, Circle(100, 100, 55, 200), settings, CancellationToken.None);

        (double mean, double spread) = Radii(result.Final);
        Assert.InRange(mean, 42, 48);        // on the edge (45), a little off as the notebook explains
        Assert.True(spread < 0.5, $"not round: {spread}");
        Assert.True(result.Iterations < 2500, "it converged");
    }

    [Fact]
    public void WithoutEdgesNearby_ItOnlyShrinks_AndAPositiveBalloonInflatesIt()
    {
        using Mat image = Disc();
        Point2d[] inside = Circle(100, 100, 20, 120);
        var settings = new SnakeSettings(Alpha: 0.01, Beta: 0.5, Gamma: 0.01, Sigma: 2, Iterations: 1500);

        using SnakeResult plain = ActiveContour.Run(image, inside, settings, CancellationToken.None);
        using SnakeResult balloon = ActiveContour.Run(image, inside, settings with { Balloon = 0.05 }, CancellationToken.None);

        Assert.True(Radii(plain.Final).Mean < 20, "flat inside the disc: only the internal energy acts - it shrinks");
        Assert.InRange(Radii(balloon.Final).Mean, 40, 50); // inflated up to the edge, held there
    }

    [Fact]
    public void GradientVectorFlow_ReachesAnEdgeTheClassicSnakeDoesNotFeel()
    {
        // A small disc far inside a large start: the plain edge force is zero up there.
        using Mat image = Disc(radius: 25);
        Point2d[] far = Circle(100, 100, 85, 160);
        var edge = new SnakeSettings(Alpha: 0.001, Beta: 0.1, Gamma: 0.01, Sigma: 1, EdgeWeight: 5, Iterations: 3000);

        using SnakeResult classic = ActiveContour.Run(image, far, edge, CancellationToken.None);
        using SnakeResult gvf = ActiveContour.Run(image, far, edge with { Force = SnakeForce.GradientVectorFlow, GvfIterations = 200 },
            CancellationToken.None);

        Assert.True(Radii(classic.Final).Mean > 60, $"the classic snake should stay far out: {Radii(classic.Final).Mean}");
        Assert.InRange(Radii(gvf.Final).Mean, 21, 30);
    }

    [Fact]
    public void Cancellation_StopsIt()
    {
        using Mat image = Disc();
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() =>
            ActiveContour.Run(image, Circle(100, 100, 55, 200), new SnakeSettings(), cancel.Token));
    }

    // ---- the node ----

    [Fact]
    public void TheNode_StartsFromItsBox_OrFromTheMask_AndFillsTheResult()
    {
        using Mat image = Disc();
        using var colour = new Mat();
        Cv2.CvtColor(image, colour, ColorConversionCodes.GRAY2BGR);
        var node = new ActiveContourNode { BoxX = 45, BoxY = 45, BoxWidth = 111, BoxHeight = 111, Alpha = 0.015, Beta = 10, Gamma = 0.001, Sigma = 2 };

        using (Evaluated boxed = Evaluate(node, colour, start: null))
        {
            using var truth = Disc();
            Assert.True(IoU(boxed.Mask, truth) > 0.85, $"IoU {IoU(boxed.Mask, truth)}");
            Assert.Equal(MatType.CV_8UC3, boxed.Overlay.Type());
            Assert.Equal(image.Size(), boxed.Force.Size());
            Assert.InRange(boxed.Iterations, 1, 2499);
        }

        using var rough = new Mat(200, 200, MatType.CV_8UC1, Scalar.All(0));
        rough[new Rect(48, 48, 105, 105)].SetTo(Scalar.All(255)); // a rough box around the disc
        using (Evaluated masked = Evaluate(node, colour, rough))
        {
            using var truth = Disc();
            Assert.True(IoU(masked.Mask, truth) > 0.85, $"IoU {IoU(masked.Mask, truth)}");
        }
    }

    [Fact]
    public void TheNode_RefusesAStartMaskOfAnotherSize()
    {
        using Mat image = Disc();
        using var small = new Mat(50, 50, MatType.CV_8UC1, Scalar.All(255));

        Assert.Contains("differ in size", Assert.Throws<InvalidOperationException>(() => Evaluate(new ActiveContourNode(), image, small).Dispose()).Message);
    }

    private sealed record Evaluated(Mat Mask, Mat Overlay, Mat Force, double Iterations) : IDisposable
    {
        public void Dispose()
        {
            Mask.Dispose();
            Overlay.Dispose();
            Force.Dispose();
        }
    }

    private static Evaluated Evaluate(ActiveContourNode node, Mat image, Mat? start)
    {
        var graph = new Graph();
        graph.AddNode(node);
        var source = graph.AddNode(new ConstantImageNode(image));
        Assert.True(graph.Connect(source.Id, "out", node.Id, ActiveContourNode.InputPort).IsSuccess);
        if (start is not null)
        {
            var mask = graph.AddNode(new ConstantImageNode(start, PortType.BinaryMask));
            Assert.True(graph.Connect(mask.Id, "out", node.Id, ActiveContourNode.StartPort).IsSuccess);
        }
        using EvaluationCache cache = GraphEvaluator.Evaluate(graph);
        NodeOutcome outcome = cache.GetOutcome(node.Id)!;
        if (outcome.Status == NodeStatus.Failed)
        {
            throw new InvalidOperationException(outcome.Message);
        }
        return new Evaluated(cache.GetImage(node.Id, ActiveContourNode.MaskPort)!.Clone(), cache.GetImage(node.Id, ActiveContourNode.OverlayPort)!.Clone(),
            cache.GetImage(node.Id, ActiveContourNode.ForcePort)!.Clone(), cache.GetNumber(node.Id, ActiveContourNode.IterationsPort)!.Value);
    }

    private sealed class ConstantImageNode : Node
    {
        private readonly Mat _image;

        public ConstantImageNode(Mat image, PortType type = PortType.Image)
        {
            _image = image;
            AddOutput("out", "Image", type);
        }

        protected override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken) =>
            _image.CopyTo(outputs.CreateImage("out"));
    }

    private static double IoU(Mat a, Mat b)
    {
        using var both = new Mat();
        using var any = new Mat();
        Cv2.BitwiseAnd(a, b, both);
        Cv2.BitwiseOr(a, b, any);
        return (double)Cv2.CountNonZero(both) / Cv2.CountNonZero(any);
    }

    // ---- the reference: scikit-image ----

    /// <summary>
    /// scikit-image's active_contour and this snake from the same start, with the parameters of the notebook the node
    /// was checked against: the white disc, and one coin of scikit-image's "coins" (a start around that coin - the
    /// notebook's own start lies between three coins, where both snakes wander into different local minima, which says
    /// nothing about either). The curves end within about a pixel.
    /// </summary>
    [ScikitImageTheory]
    [InlineData("disc", 100, 100, 55, 200, 0.015, 10.0, 0.001, 2.0)]
    [InlineData("coins", 125, 103, 25, 200, 0.015, 1.0, 0.01, 2.0)]
    public void ItEndsWhereScikitImagesSnakeEnds(string picture, int row, int column, int radius, int count, double alpha, double beta,
        double gamma, double sigma)
    {
        string script = Path.Combine(_folder, "skimage_snake.py");
        string imageFile = Path.Combine(_folder, picture + ".png");
        File.WriteAllText(script, """
            import sys
            import cv2
            import numpy as np
            from skimage import data
            from skimage.filters import gaussian
            from skimage.segmentation import active_contour

            picture, image_file = sys.argv[1], sys.argv[2]
            row, column, radius, count = (int(v) for v in sys.argv[3:7])
            alpha, beta, gamma, sigma = (float(v) for v in sys.argv[7:11])
            if picture == "disc":
                img = np.zeros((200, 200), np.uint8)
                cv2.circle(img, (100, 100), 45, 255, -1)
            else:
                img = data.coins()
            cv2.imwrite(image_file, img)
            s = 2 * np.pi * np.arange(count) / count
            init = np.column_stack([row + radius * np.sin(s), column + radius * np.cos(s)])
            smooth = gaussian(img, sigma=sigma, mode="nearest", truncate=4.0, preserve_range=False)
            snake = active_contour(smooth, init, alpha=alpha, beta=beta, gamma=gamma, w_line=0, w_edge=1,
                                   max_px_move=1.0, max_num_iter=2500, convergence=0.1)
            for r, c in snake:
                print(f"{float(c)!r} {float(r)!r}")
            """);
        string[] arguments = [script, picture, imageFile, .. new[] { row, column, radius, count }.Select(v => v.ToString(CultureInfo.InvariantCulture)),
            .. new[] { alpha, beta, gamma, sigma }.Select(v => v.ToString("R", CultureInfo.InvariantCulture))];
        (int exit, string output) = PythonEnvironment.Run(PythonEnvironment.NodeExecutable!, arguments, TimeSpan.FromMinutes(2));
        Assert.True(exit == 0, output);
        Point2d[] reference = output.Trim().Split('\n').Select(line => line.Trim().Split(' '))
            .Select(v => new Point2d(double.Parse(v[0], CultureInfo.InvariantCulture), double.Parse(v[1], CultureInfo.InvariantCulture))).ToArray();

        using Mat image = ImageFile.Load(imageFile);
        var start = new Point2d[count];
        for (int k = 0; k < count; k++)
        {
            double s = 2 * Math.PI * k / count;
            start[k] = new Point2d(column + radius * Math.Cos(s), row + radius * Math.Sin(s));
        }
        using SnakeResult ours = ActiveContour.Run(image, start, new SnakeSettings(alpha, beta, gamma, Sigma: sigma), CancellationToken.None);

        // The curves, not the points: a snake's points slide along it (each implementation a little differently), so
        // every point is measured to the nearest place on the OTHER curve - both ways.
        double[] apart = [.. ours.Final.Select(p => ToCurve(p, reference)), .. reference.Select(p => ToCurve(p, ours.Final))];
        double moved = reference.Select(p => ToCurve(p, start)).Average();
        Assert.True(moved > 3, $"the reference must really move ({moved:0.0} px), or the comparison proves nothing");
        Assert.True(apart.Average() < 1.0, $"on average {apart.Average():0.00} px apart (at most {apart.Max():0.00})");
        Assert.True(apart.Max() < 2.5, $"at most {apart.Max():0.00} px apart");
    }

    /// <summary>The distance from a point to a closed polyline (its nearest segment).</summary>
    private static double ToCurve(Point2d p, Point2d[] curve)
    {
        double best = double.PositiveInfinity;
        for (int i = 0; i < curve.Length; i++)
        {
            Point2d a = curve[i], b = curve[(i + 1) % curve.Length];
            double dx = b.X - a.X, dy = b.Y - a.Y, length = dx * dx + dy * dy;
            double t = length > 0 ? Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / length, 0, 1) : 0;
            double ex = a.X + t * dx - p.X, ey = a.Y + t * dy - p.Y;
            best = Math.Min(best, Math.Sqrt(ex * ex + ey * ey));
        }
        return best;
    }
}
