using OpenCvSharp;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Export.Python;
using VisionNodes.Core.IO;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.IO;
using VisionNodes.Core.Registry;
using VisionNodes.Core.Tests.Export;

namespace VisionNodes.Core.Tests.IO;

/// <summary>16-bit images (microscopy, thermal): how they become 8 bits - in the app and in the exported script.</summary>
public sealed class DeepImageTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "visionnodes-deep", Guid.NewGuid().ToString("N"));

    public DeepImageTests() => Directory.CreateDirectory(_folder);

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

    /// <summary>
    /// A dark 16-bit image, like fluorescence: background 1000, a square of 3000 (of 65535) - and one hot pixel at
    /// 65000, the kind of outlier that spoils a plain darkest-to-brightest stretch.
    /// </summary>
    private string DarkImage(string name = "dark.png", int channels = 1)
    {
        using var image = new Mat(40, 60, MatType.CV_16UC(channels), Scalar.All(1000));
        image[new Rect(20, 10, 20, 20)].SetTo(Scalar.All(3000));
        image[new Rect(0, 0, 1, 1)].SetTo(Scalar.All(65000));
        string path = Path.Combine(_folder, name);
        Cv2.ImWrite(path, image);
        return path;
    }

    private static byte At(Mat image, int x, int y) => image.At<byte>(y, x);

    [Fact]
    public void Stretch_UsesTheLevelsTheImageReallyHas_IgnoringAnOutlier()
    {
        using Mat image = ImageFile.Load(DarkImage(), DeepImageConversion.Stretch);

        Assert.Equal(MatType.CV_8UC1, image.Type());
        Assert.Equal((0, 255), (At(image, 5, 35), At(image, 30, 20))); // background black, square white
    }

    [Fact]
    public void FullRange_AndDivide_KeepTheImageDark()
    {
        using Mat full = ImageFile.Load(DarkImage(), DeepImageConversion.FullRange);
        using Mat divided = ImageFile.Load(DarkImage(), DeepImageConversion.Divide);

        // Full range: the hot pixel is the white; (3000 - 1000) / 64000 x 255 = 8.
        Assert.Equal((0, 8), (At(full, 5, 35), At(full, 30, 20)));
        // Divided by 256 (OpenCV's own way, rounded down): 1000 -> 3, 3000 -> 11.
        Assert.Equal((3, 11), (At(divided, 5, 35), At(divided, 30, 20)));
    }

    [Fact]
    public void AColour16BitImage_StaysColour_AndAnImageWithOneValue_IsDivided()
    {
        using Mat colour = ImageFile.Load(DarkImage("colour.png", channels: 3));
        Assert.Equal(MatType.CV_8UC3, colour.Type());

        using (var flat = new Mat(4, 4, MatType.CV_16UC1, Scalar.All(5000)))
        {
            Cv2.ImWrite(Path.Combine(_folder, "flat.png"), flat);
        }
        using Mat image = ImageFile.Load(Path.Combine(_folder, "flat.png")); // nothing to stretch
        Assert.Equal(19, At(image, 0, 0)); // 5000 / 256 = 19.5, rounded down like OpenCV
    }

    [Fact]
    public void An8BitImage_IsNotChanged()
    {
        using var original = new Mat(4, 4, MatType.CV_8UC1, Scalar.All(77));
        Cv2.ImWrite(Path.Combine(_folder, "eight.png"), original);

        using Mat image = ImageFile.Load(Path.Combine(_folder, "eight.png"));

        Assert.Equal(77, At(image, 2, 2));
    }

    /// <summary>The exported script reads 16-bit images exactly like the app, for every choice.</summary>
    [PythonTheory]
    [InlineData(DeepImageConversion.Stretch)]
    [InlineData(DeepImageConversion.FullRange)]
    [InlineData(DeepImageConversion.Divide)]
    public void TheExportedScript_ReadsThemLikeTheApp(DeepImageConversion deep)
    {
        string input = DarkImage("colour.png", channels: 3);
        var graph = new Graph();
        var load = graph.AddNode(new LoadImageNode { FilePath = input, DeepImages = deep });
        var output = graph.AddNode(new OutputNode { FileName = "{name}_out", Format = ResultFormat.Png });
        Assert.True(graph.Connect(load.Id, LoadImageNode.OutputPort, output.Id, OutputNode.InputPort).IsSuccess);

        string script = Path.Combine(_folder, "pipeline.py");
        File.WriteAllText(script, PythonExporter.Export(graph, graph, [], NodeRegistry.CreateDefault()).Code);
        string results = Path.Combine(_folder, "results");
        (int exit, string printed) = PythonEnvironment.Run(PythonEnvironment.Executable!, [script, input, "-o", results],
            TimeSpan.FromMinutes(2));
        Assert.True(exit == 0, printed);

        using EvaluationCache cache = GraphEvaluator.Evaluate(graph);
        Mat expected = cache.GetImage(load.Id, LoadImageNode.OutputPort)!;
        using Mat actual = Cv2.ImRead(Path.Combine(results, "colour_out.png"), ImreadModes.Unchanged);
        Assert.Equal(expected.Type(), actual.Type());
        Assert.Equal(0, Cv2.Norm(expected, actual, NormTypes.L1));
    }
}
