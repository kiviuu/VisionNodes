using OpenCvSharp;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.IO;
using VisionNodes.Core.Nodes.IO;
using static VisionNodes.Core.Tests.Nodes.NodeHarness;

namespace VisionNodes.Core.Tests.Nodes;

public sealed class ImageFolderNodeTests : IDisposable
{
    // Polish letters on purpose: the folder path must work with any Unicode name.
    private readonly string _folder =
        Path.Combine(Path.GetTempPath(), "VisionNodes.Tests", "zdjęcia " + Guid.NewGuid().ToString("N"));

    public ImageFolderNodeTests()
    {
        Directory.CreateDirectory(_folder);
        // Different widths, so a test can tell which file was loaded.
        Write("c.png", width: 30);
        Write("a.jpg", width: 10);
        Write("B.bmp", width: 20);
        File.WriteAllText(Path.Combine(_folder, "notes.txt"), "not an image");
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private void Write(string name, int width)
    {
        using var image = new Mat(8, width, MatType.CV_8UC1, Scalar.All(100));
        ImageFile.Save(image, Path.Combine(_folder, name));
    }

    [Fact]
    public void GetFiles_AllImages_SortedByNameIgnoringCase()
    {
        var node = new ImageFolderNode { Folder = _folder };

        Assert.Equal(["a.jpg", "B.bmp", "c.png"], node.GetFiles().Select(Path.GetFileName));
    }

    [Fact]
    public void GetFiles_WithFilter()
    {
        var node = new ImageFolderNode { Folder = _folder, Filter = "*.png; *.bmp" };

        Assert.Equal(["B.bmp", "c.png"], node.GetFiles().Select(Path.GetFileName));
    }

    [Fact]
    public void Editor_ShowsThePreviewImage()
    {
        var node = new ImageFolderNode { Folder = _folder, PreviewIndex = 2 };

        using EvaluationCache cache = Run(node);

        Assert.Equal(20, cache.GetImage(node.Id, ImageFolderNode.OutputPort)!.Width); // B.bmp
    }

    [Fact]
    public void PreviewBeyondTheLastImage_FailsWithMessage()
    {
        AssertFails(new ImageFolderNode { Folder = _folder, PreviewIndex = 4 }, "between 1 and 3");
    }

    [Fact]
    public void NoFolder_FailsWithMessage()
    {
        AssertFails(new ImageFolderNode(), "No folder selected");
    }

    private static void AssertFails(ImageFolderNode node, string expectedMessage)
    {
        using EvaluationCache cache = RunUnchecked(node);

        Assert.Equal(NodeStatus.Failed, cache.GetOutcome(node.Id)?.Status);
        Assert.Contains(expectedMessage, cache.GetOutcome(node.Id)?.Message);
    }
}
