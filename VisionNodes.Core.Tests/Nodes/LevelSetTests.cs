using System.Globalization;
using OpenCvSharp;
using VisionNodes.Core.Algorithms;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.IO;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.Segmentation;
using VisionNodes.Core.Tests.Export;

namespace VisionNodes.Core.Tests.Nodes;

/// <summary>The morphological level sets: starts, both models, topology, colour, the node - and scikit-image as the reference.</summary>
public sealed class LevelSetTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "visionnodes-levelset", Guid.NewGuid().ToString("N"));

    public LevelSetTests() => Directory.CreateDirectory(_folder);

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

    private static Mat Discs(params (int X, int Y, int Radius)[] discs)
    {
        var mask = new Mat(120, 160, MatType.CV_8UC1, Scalar.All(0));
        foreach ((int x, int y, int r) in discs)
        {
            Cv2.Circle(mask, new Point(x, y), r, Scalar.All(255), -1);
        }
        return mask;
    }

    /// <summary>Gray 60 background, the shapes at 160, Gaussian noise of sigma 25 (fixed seed).</summary>
    private static Mat Noisy(Mat shapes)
    {
        var image = new Mat(shapes.Size(), MatType.CV_8UC1, Scalar.All(60));
        image.SetTo(Scalar.All(160), shapes);
        var random = new Random(7);
        Span<byte> pixels = image.AsSpan<byte>();
        for (int i = 0; i < pixels.Length; i++)
        {
            // Box-Muller: a normal sample from two uniform ones.
            double normal = Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble());
            pixels[i] = (byte)Math.Clamp(Math.Round(pixels[i] + 25 * normal), 0, 255);
        }
        return image;
    }

    private static double IoU(Mat a, Mat b)
    {
        using var both = new Mat();
        using var any = new Mat();
        Cv2.BitwiseAnd(a, b, both);
        Cv2.BitwiseOr(a, b, any);
        return (double)Cv2.CountNonZero(both) / Cv2.CountNonZero(any);
    }

    /// <summary>Objects of at least 20 pixels: noise may leave a speck or two, the shapes are much larger.</summary>
    private static int Objects(Mat mask)
    {
        using var labels = new Mat();
        using var stats = new Mat();
        using var centroids = new Mat();
        int count = Cv2.ConnectedComponentsWithStats(mask, labels, stats, centroids);
        return Enumerable.Range(1, count - 1).Count(label => stats.At<int>(label, (int)ConnectedComponentsTypes.Area) >= 20);
    }

    // ---- the starts ----

    [Fact]
    public void TheCheckerboard_IsScikitImages()
    {
        using Mat board = LevelSet.Checkerboard(new Size(7, 4), 2);

        // Rows 0-1 start with 0 0 1 1 0 0 1, rows 2-3 the other way round.
        Assert.Equal(new byte[] { 0, 0, 1, 1, 0, 0, 1 }, Row(board, 0));
        Assert.Equal(new byte[] { 0, 0, 1, 1, 0, 0, 1 }, Row(board, 1));
        Assert.Equal(new byte[] { 1, 1, 0, 0, 1, 1, 0 }, Row(board, 3));
    }

    private static byte[] Row(Mat mat, int y) => Enumerable.Range(0, mat.Width).Select(x => mat.At<byte>(y, x)).ToArray();

    [Fact]
    public void TheBoxEllipse_IsCentredInTheBox_EvenWhenItsSizeIsEven()
    {
        using Mat start = LevelSet.Ellipse(new Size(30, 20), new Rect(5, 4, 20, 10));

        using var found = new Mat();
        Cv2.FindNonZero(start, found);
        found.GetArray(out Point[] points);
        Assert.Equal(5, points.Min(p => p.X));
        Assert.Equal(24, points.Max(p => p.X));
        Assert.Equal(4, points.Min(p => p.Y));
        Assert.Equal(13, points.Max(p => p.Y));
        Assert.Equal(1, start.At<byte>(8, 14));
    }

    // ---- Chan-Vese ----

    [Fact]
    public void ChanVese_FindsNoisyObjectsFromACheckerboard()
    {
        using Mat shapes = Discs((45, 60, 25), (115, 55, 18));
        using Mat image = Noisy(shapes);
        using Mat start = LevelSet.Checkerboard(image.Size(), 5);

        using LevelSetResult result = LevelSet.Run(image, start, new LevelSetSettings(Iterations: 300, Smoothing: 3), CancellationToken.None);

        // From a checkerboard either region may end up "inside": here it is the background.
        using var objects = new Mat();
        Cv2.BitwiseNot(result.Mask, objects);
        Assert.True(IoU(objects, shapes) > 0.95, $"IoU {IoU(objects, shapes):0.000}");
        Assert.Equal(2, Objects(objects));
        Assert.Null(result.StoppingImage);
    }

    [Fact]
    public void ChanVese_StopsWhenTheRegionNoLongerChanges()
    {
        using Mat image = Discs((45, 60, 25), (115, 55, 18)); // clean: nothing keeps flickering on the border
        using Mat start = LevelSet.Checkerboard(image.Size(), 5);

        using LevelSetResult result = LevelSet.Run(image, start, new LevelSetSettings(Iterations: 300), CancellationToken.None);
        using LevelSetResult once = LevelSet.Run(image, start, new LevelSetSettings(Iterations: result.Iterations - 2), CancellationToken.None);

        Assert.InRange(result.Iterations, 3, 299);
        // Stopped when the region was what it had been two iterations earlier - here it flips the discs' four extreme
        // pixels back and forth (the smoothing's two halves disagree on them), which "unchanged since the last
        // iteration" would never notice.
        Assert.Equal(0, Cv2.Norm(result.Mask, once.Mask, NormTypes.L1));
    }

    [Fact]
    public void ChanVese_SplitsOneStartIntoTwoObjects()
    {
        using Mat shapes = Discs((45, 60, 22), (115, 60, 22));
        using Mat image = Noisy(shapes);
        using Mat start = LevelSet.Ellipse(image.Size(), new Rect(15, 25, 130, 70)); // ONE region around both

        using LevelSetResult result = LevelSet.Run(image, start, new LevelSetSettings(Iterations: 300, Smoothing: 2), CancellationToken.None);

        Assert.Equal(2, Objects(result.Mask)); // a snake could never do this: its curve stays one curve
        Assert.True(IoU(result.Mask, shapes) > 0.95, $"IoU {IoU(result.Mask, shapes):0.000}");
    }

    [Fact]
    public void ChanVese_OnColour_SeparatesWhatGrayCannot()
    {
        // Green background and a red disc of the same brightness: in gray they are one uniform area.
        using Mat shapes = Discs((80, 60, 30));
        using var image = new Mat(shapes.Size(), MatType.CV_8UC3, new Scalar(0, 100, 0));
        image.SetTo(new Scalar(0, 0, 196), shapes);
        using var gray = new Mat();
        Cv2.CvtColor(image, gray, ColorConversionCodes.BGR2GRAY);
        Cv2.MinMaxLoc(gray, out double darkest, out double brightest);
        Assert.True(brightest - darkest <= 1, "in gray the picture is flat");

        using Mat start = LevelSet.Checkerboard(image.Size(), 6);
        var settings = new LevelSetSettings(Iterations: 200);
        using LevelSetResult colour = LevelSet.Run(image, start, settings, CancellationToken.None);
        using LevelSetResult grayOnly = LevelSet.Run(gray, start, settings, CancellationToken.None);

        using var flipped = new Mat();
        Cv2.BitwiseNot(colour.Mask, flipped);
        double found = Math.Max(IoU(colour.Mask, shapes), IoU(flipped, shapes)); // either side may be "inside"
        Assert.True(found > 0.97, $"colour IoU {found:0.000}");
        Assert.True(IoU(grayOnly.Mask, shapes) < 0.5, "gray sees no object");
    }

    // ---- geodesic ----

    [Fact]
    public void Geodesic_ShrinksOntoTheEdge_AndShowsWhereItStops()
    {
        using Mat shapes = Discs((80, 60, 30));
        using var image = new Mat(shapes.Size(), MatType.CV_8UC1, Scalar.All(50));
        image.SetTo(Scalar.All(200), shapes);
        using Mat start = LevelSet.Ellipse(image.Size(), new Rect(20, 5, 120, 110));

        // Threshold by hand: on a flat synthetic background the automatic one (40th percentile of g) is 1, and the
        // balloon would act nowhere (as in scikit-image).
        using LevelSetResult result = LevelSet.Run(image, start, new LevelSetSettings(LevelSetModel.Geodesic, Iterations: 400, Threshold: 0.5),
            CancellationToken.None);

        Assert.True(IoU(result.Mask, shapes) > 0.93, $"IoU {IoU(result.Mask, shapes):0.000}");
        Assert.True(result.Iterations < 400, "it stopped on the edge");
        Assert.NotNull(result.StoppingImage);
        Assert.True(result.StoppingImage.At<byte>(60, 110) < 100, "dark on the edge");
        Assert.Equal(255, result.StoppingImage.At<byte>(5, 5)); // flat: g = 1
    }

    [Fact]
    public void Geodesic_WithAPositiveBalloon_GrowsFromInside()
    {
        using Mat shapes = Discs((80, 60, 35));
        using var image = new Mat(shapes.Size(), MatType.CV_8UC1, Scalar.All(50));
        image.SetTo(Scalar.All(200), shapes);
        using Mat start = LevelSet.Ellipse(image.Size(), new Rect(70, 50, 20, 20));

        using LevelSetResult result = LevelSet.Run(image, start, new LevelSetSettings(LevelSetModel.Geodesic, Iterations: 300, Balloon: 1, Threshold: 0.5),
            CancellationToken.None);

        Assert.True(IoU(result.Mask, shapes) > 0.93, $"IoU {IoU(result.Mask, shapes):0.000}");
    }

    [Fact]
    public void Cancellation_StopsIt()
    {
        using Mat image = Discs((80, 60, 30));
        using Mat start = LevelSet.Checkerboard(image.Size(), 5);
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() => LevelSet.Run(image, start, new LevelSetSettings(), cancel.Token));
    }

    // ---- the node ----

    [Fact]
    public void TheNode_StartsFromTheBox_TheCheckerboard_OrTheMask()
    {
        using Mat shapes = Discs((80, 60, 30));
        using Mat gray = Noisy(shapes);
        using var image = new Mat();
        Cv2.CvtColor(gray, image, ColorConversionCodes.GRAY2BGRA); // BGRA: the alpha is dropped, not compared

        using (Evaluated boxed = Evaluate(new LevelSetNode(), image, start: null))
        {
            Assert.True(IoU(boxed.Mask, shapes) > 0.95, $"IoU {IoU(boxed.Mask, shapes):0.000}");
            Assert.Equal(MatType.CV_8UC3, boxed.Overlay.Type());
            Assert.Null(boxed.Stopping); // Chan-Vese: the optional output stays empty
        }
        using (Evaluated board = Evaluate(new LevelSetNode { Start = LevelSetStart.Checkerboard, Smoothing = 3 }, image, start: null))
        {
            using var objects = new Mat();
            Cv2.BitwiseNot(board.Mask, objects); // the background ended "inside"
            Assert.True(Math.Max(IoU(board.Mask, shapes), IoU(objects, shapes)) > 0.95);
        }

        using Mat rough = Discs((80, 60, 45));
        using (Evaluated geodesic = Evaluate(new LevelSetNode { Model = LevelSetModel.Geodesic, Smoothing = 2 }, image, rough))
        {
            Assert.True(IoU(geodesic.Mask, shapes) > 0.9, $"IoU {IoU(geodesic.Mask, shapes):0.000}");
            Assert.NotNull(geodesic.Stopping);
            Assert.InRange(geodesic.Iterations, 3, 199); // it ends flipping a few pixels between two states: stopped
        }
    }

    [Fact]
    public void TheNode_RefusesAStartMaskOfAnotherSize()
    {
        using Mat image = Discs((80, 60, 30));
        using var small = new Mat(50, 50, MatType.CV_8UC1, Scalar.All(255));

        Assert.Contains("differ in size", Assert.Throws<InvalidOperationException>(() => Evaluate(new LevelSetNode(), image, small).Dispose()).Message);
    }

    private sealed record Evaluated(Mat Mask, Mat Overlay, Mat? Stopping, double Iterations) : IDisposable
    {
        public void Dispose()
        {
            Mask.Dispose();
            Overlay.Dispose();
            Stopping?.Dispose();
        }
    }

    private static Evaluated Evaluate(LevelSetNode node, Mat image, Mat? start)
    {
        var graph = new Graph();
        graph.AddNode(node);
        var source = graph.AddNode(new ConstantImageNode(image));
        Assert.True(graph.Connect(source.Id, "out", node.Id, LevelSetNode.InputPort).IsSuccess);
        if (start is not null)
        {
            var mask = graph.AddNode(new ConstantImageNode(start, PortType.BinaryMask));
            Assert.True(graph.Connect(mask.Id, "out", node.Id, LevelSetNode.StartPort).IsSuccess);
        }
        using EvaluationCache cache = GraphEvaluator.Evaluate(graph);
        NodeOutcome outcome = cache.GetOutcome(node.Id)!;
        if (outcome.Status == NodeStatus.Failed)
        {
            throw new InvalidOperationException(outcome.Message);
        }
        return new Evaluated(cache.GetImage(node.Id, LevelSetNode.MaskPort)!.Clone(), cache.GetImage(node.Id, LevelSetNode.OverlayPort)!.Clone(),
            cache.GetImage(node.Id, LevelSetNode.StoppingPort)?.Clone(), cache.GetNumber(node.Id, LevelSetNode.IterationsPort)!.Value);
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

    // ---- the reference: scikit-image ----

    /// <summary>
    /// scikit-image's own gallery examples (plot_morphsnakes): Chan-Vese on "camera" from a checkerboard, the geodesic
    /// contour on "coins" from a square, both with the gallery's parameters - and this level set from the same start.
    /// Chan-Vese is the same algorithm step by step (only the means without scikit-image's 1e-8), so the regions are
    /// nearly identical; the geodesic stopping image is computed a little differently (blur + central differences instead
    /// of Gaussian derivatives), so there the regions only have to agree closely.
    /// </summary>
    [ScikitImageTheory]
    [InlineData("chan-vese", 0.995)]
    [InlineData("geodesic", 0.97)]
    public void ItSegmentsAsScikitImagesMorphologicalSnakes(string model, double agreement)
    {
        string script = Path.Combine(_folder, "skimage_levelset.py");
        File.WriteAllText(script, """
            import sys
            import cv2
            import numpy as np
            from skimage import data, img_as_float
            from skimage.segmentation import (checkerboard_level_set, inverse_gaussian_gradient,
                                              morphological_chan_vese, morphological_geodesic_active_contour)

            model, folder = sys.argv[1], sys.argv[2]
            if model == "chan-vese":
                image = data.camera()
                init = checkerboard_level_set(image.shape, 6)
                result = morphological_chan_vese(img_as_float(image), num_iter=35, init_level_set=init, smoothing=3)
            else:
                image = data.coins()
                gimage = inverse_gaussian_gradient(img_as_float(image))
                init = np.zeros(image.shape, dtype=np.int8)
                init[10:-10, 10:-10] = 1
                result = morphological_geodesic_active_contour(gimage, num_iter=230, init_level_set=init, smoothing=1,
                                                               balloon=-1, threshold=0.69)
            cv2.imwrite(folder + "/image.png", image)
            cv2.imwrite(folder + "/start.png", (init > 0).astype(np.uint8) * 255)
            cv2.imwrite(folder + "/reference.png", (result > 0).astype(np.uint8) * 255)
            """);
        (int exit, string output) = PythonEnvironment.Run(PythonEnvironment.NodeExecutable!, [script, model, _folder], TimeSpan.FromMinutes(2));
        Assert.True(exit == 0, output);

        using Mat image = ImageFile.Load(Path.Combine(_folder, "image.png"));
        using Mat startMask = Cv2.ImRead(Path.Combine(_folder, "start.png"), ImreadModes.Grayscale);
        using Mat reference = Cv2.ImRead(Path.Combine(_folder, "reference.png"), ImreadModes.Grayscale);
        using Mat start = LevelSet.FromMask(startMask);
        LevelSetSettings settings = model == "chan-vese"
            ? new LevelSetSettings(Iterations: 35, Smoothing: 3)
            : new LevelSetSettings(LevelSetModel.Geodesic, Iterations: 230, Smoothing: 1, Balloon: -1, EdgeSigma: 5, EdgeAlpha: 100, Threshold: 0.69);

        using LevelSetResult ours = LevelSet.Run(image, start, settings, CancellationToken.None);

        double iou = IoU(ours.Mask, reference);
        Assert.True(Cv2.CountNonZero(reference) > image.Width * image.Height / 20, "the reference found something");
        Assert.True(iou > agreement, $"IoU with scikit-image {iou.ToString("0.0000", CultureInfo.InvariantCulture)}");
    }
}
