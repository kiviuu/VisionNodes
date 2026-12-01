using OpenCvSharp;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.IO;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.Histogram;
using static VisionNodes.Core.Tests.Nodes.NodeHarness;

namespace VisionNodes.Core.Tests.Nodes;

public sealed class HistogramAndFileTests : IDisposable
{
    // Polish letters on purpose: ImageFile must not depend on OpenCV's ANSI file paths.
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "VisionNodes.Tests", "eksport ąę " + Guid.NewGuid().ToString("N"));

    public HistogramAndFileTests() => Directory.CreateDirectory(_directory);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    /// <summary>Low-contrast gray image: values 50..99 in a 10 x 50 ramp.</summary>
    private static Mat LowContrast() =>
        GrayFrom(10, 50, Enumerable.Range(0, 500).Select(i => (byte)(50 + i % 50)).ToArray());

    // ---- ImageFile ----

    [Theory]
    [InlineData("wynik.png")]
    [InlineData("wynik.bmp")]
    [InlineData("wynik.tiff")]
    public void SaveThenLoad_LosslessFormats_RoundTripExactly(string fileName)
    {
        using Mat original = LowContrast();
        string path = Path.Combine(_directory, fileName);

        ImageFile.Save(original, path);
        using Mat loaded = ImageFile.Load(path);

        Assert.Equal(Pixels(original), Pixels(loaded));
    }

    [Fact]
    public void Save_Jpeg_IsReadableAndClose()
    {
        using var original = new Mat(16, 16, MatType.CV_8UC3, new Scalar(40, 120, 200));
        string path = Path.Combine(_directory, "zdjęcie.jpg");

        ImageFile.Save(original, path, jpegQuality: 90);
        using Mat loaded = ImageFile.Load(path);

        Vec3b pixel = loaded.At<Vec3b>(8, 8);
        Assert.InRange(pixel.Item2, 190, 210); // lossy, but close
    }

    [Fact]
    public void Save_LabelMap_WritesColourVisualisation()
    {
        using var labels = new Mat(8, 8, MatType.CV_32SC1, Scalar.All(0));
        labels.Set(2, 2, 1);
        string path = Path.Combine(_directory, "etykiety.png");

        ImageFile.Save(labels, path);
        using Mat loaded = ImageFile.Load(path);

        Assert.Equal(3, loaded.Channels());
        Assert.NotEqual(new Vec3b(0, 0, 0), loaded.At<Vec3b>(2, 2)); // the object got a colour
    }

    [Fact]
    public void Save_UnknownExtension_Throws()
    {
        using Mat image = LowContrast();

        Assert.Throws<NotSupportedException>(() => ImageFile.Save(image, Path.Combine(_directory, "x.gif2")));
    }

    // ---- Histogram adjust ----

    [Fact]
    public void Normalize_StretchesRangeToLowHigh()
    {
        using Mat image = LowContrast(); // 50..99
        var node = new HistogramAdjustNode { Operation = HistogramOperation.Normalize, Low = 0, High = 255 };

        using EvaluationCache cache = Run(node, image, PortType.GrayImage);
        Cv2.MinMaxLoc(cache.GetImage(node.Id, HistogramAdjustNode.OutputPort)!, out double min, out double max);

        Assert.Equal((0.0, 255.0), (min, max));
    }

    [Theory]
    [InlineData(HistogramOperation.Equalize)]
    [InlineData(HistogramOperation.Clahe)]
    public void Equalization_IncreasesContrast(HistogramOperation operation)
    {
        using Mat image = LowContrast(); // spread of 49 levels
        var node = new HistogramAdjustNode { Operation = operation, ClipLimit = 40 };

        using EvaluationCache cache = Run(node, image, PortType.GrayImage);
        Mat result = cache.GetImage(node.Id, HistogramAdjustNode.OutputPort)!;
        Cv2.MinMaxLoc(result, out double min, out double max);

        Assert.Equal(MatType.CV_8UC1, result.Type());
        Assert.True(max - min > 100, $"spread {max - min}");
    }

    [Fact]
    public void Normalize_LowAboveHigh_Fails()
    {
        using Mat image = LowContrast();
        var graph = new Graph();
        var source = graph.AddNode(new MatSourceNode(PortType.GrayImage, image));
        var node = graph.AddNode(new HistogramAdjustNode { Operation = HistogramOperation.Normalize, Low = 200, High = 100 });
        graph.Connect(source.Id, "out", node.Id, HistogramAdjustNode.InputPort);

        using EvaluationCache cache = GraphEvaluator.Evaluate(graph);

        Assert.Equal(NodeStatus.Failed, cache.GetOutcome(node.Id)?.Status);
    }

    // ---- Histogram plot ----

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void Plot_DrawsCurvesOnFixedSizeCanvas(int channels)
    {
        using var image = new Mat(20, 20, MatType.CV_8UC(channels), Scalar.All(128));
        var node = new HistogramPlotNode();

        using EvaluationCache cache = Run(node, image, PortType.Image);
        Mat plot = cache.GetImage(node.Id, HistogramPlotNode.OutputPort)!;

        Assert.Equal((new Size(512, 240), MatType.CV_8UC3), (plot.Size(), plot.Type()));
        // All pixels have value 128: the curve jumps to the top at x = 256 (bin 128).
        using var column = new Mat();
        Cv2.Reduce(plot, column, ReduceDimension.Row, ReduceTypes.Max, -1);
        Assert.True(column.At<Vec3b>(0, 256).Item0 > 32 || column.At<Vec3b>(0, 256).Item2 > 32);
    }
}
