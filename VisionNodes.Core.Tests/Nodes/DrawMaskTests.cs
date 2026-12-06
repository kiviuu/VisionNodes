using OpenCvSharp;
using VisionNodes.Core.Algorithms;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.Segmentation;
using VisionNodes.Core.Registry;
using static VisionNodes.Core.Tests.Nodes.NodeHarness;

namespace VisionNodes.Core.Tests.Nodes;

public class DrawMaskTests
{
    [Fact]
    public void Strokes_AreReadBack_AsWritten()
    {
        var paint = new MaskStroke(false, 8, [(10, 20), (12, 24)]);
        var erase = new MaskStroke(true, 3, [(-4, 5)]);

        string text = MaskStrokes.Append(MaskStrokes.Append("", paint), erase);
        IReadOnlyList<MaskStroke> read = MaskStrokes.Parse(text);

        Assert.Equal("+8: 10,20 12,24; -3: -4,5", text);
        Assert.Equal(2, read.Count);
        Assert.Equal((paint.Erase, paint.Radius), (read[0].Erase, read[0].Radius));
        Assert.Equal(paint.Points, read[0].Points);
        Assert.Equal((erase.Erase, erase.Radius), (read[1].Erase, read[1].Radius));
        Assert.Equal(erase.Points, read[1].Points);
        Assert.Empty(MaskStrokes.Parse("  ; "));
    }

    [Theory]
    [InlineData("8: 1,2", "must start with +")]
    [InlineData("+0: 1,2", "radius of 1")]
    [InlineData("+5 1,2", "colon")]
    [InlineData("+5: 1;2", "\"1\" is not a point")] // ";" ends the stroke: "1" alone is no point
    [InlineData("+5: 1,2 3", "\"3\" is not a point")]
    [InlineData("+5:", "has no points")]
    public void ATypingMistake_IsExplained(string text, string expected)
    {
        var error = Assert.Throws<FormatException>(() => MaskStrokes.Parse(text));
        Assert.Contains(expected, error.Message);
    }

    [Fact]
    public void Erasing_RemovesWhatWasPainted_InOrder()
    {
        using var mask = new Mat(60, 80, MatType.CV_8UC1, Scalar.All(0));
        MaskStrokes.Draw(mask, MaskStrokes.Parse("+10: 10,30 70,30; -3: 40,0 40,59; +1: -20,-20 200,-5"));

        Assert.Equal(255, mask.At<byte>(30, 20));  // painted
        Assert.Equal(0, mask.At<byte>(30, 40));    // erased across the band
        Assert.Equal(255, mask.At<byte>(30, 45));  // the erase stroke is only 7 pixels wide
        Assert.Equal(0, mask.At<byte>(5, 5));      // never painted; the stroke outside the image changed nothing
    }

    [Fact]
    public void Thin_KeepsTheEnds_DropsPointsCloserThanAThirdOfTheRadius()
    {
        (int X, int Y)[] drag = [(0, 0), (1, 0), (2, 0), (3, 0), (4, 0), (9, 0), (10, 0)];

        Assert.Equal([(0, 0), (3, 0), (9, 0), (10, 0)], MaskStrokes.Thin(drag, radius: 9)); // step 3
        Assert.Equal(drag, MaskStrokes.Thin(drag, radius: 1));                              // step 1: all
    }

    private static Mat RunNode(DrawMaskNode node, Mat image)
    {
        using EvaluationCache cache = Run(node, image, PortType.Image);
        Assert.Equal(NodeStatus.Succeeded, cache.GetOutcome(node.Id)?.Status);
        return cache.GetImage(node.Id, DrawMaskNode.OutputPort)!.Clone();
    }

    [Fact]
    public void TheMask_HasTheImagesSize_AndIsEmptyUntilPainted()
    {
        using var image = new Mat(30, 50, MatType.CV_8UC3, Scalar.All(90));

        using Mat empty = RunNode(new DrawMaskNode(), image);
        using Mat inverted = RunNode(new DrawMaskNode { Invert = true }, image);
        using Mat painted = RunNode(new DrawMaskNode { Strokes = "+2: 10,10" }, image);

        Assert.Equal((new Size(50, 30), MatType.CV_8UC1), (empty.Size(), empty.Type()));
        Assert.Equal(0, Cv2.CountNonZero(empty));
        Assert.Equal(50 * 30, Cv2.CountNonZero(inverted));
        Assert.Equal(13, Cv2.CountNonZero(painted)); // a filled circle of radius 2
    }

    [Fact]
    public void AMistypedStroke_FailsTheNode_InWords()
    {
        using var image = new Mat(10, 10, MatType.CV_8UC1, Scalar.All(0));
        var node = new DrawMaskNode { Strokes = "+2: oops" };

        using EvaluationCache cache = RunUnchecked(node, ("in", image, PortType.GrayImage));

        Assert.Equal(NodeStatus.Failed, cache.GetOutcome(node.Id)?.Status);
        Assert.Contains("not a point", cache.GetOutcome(node.Id)?.Message);
    }

    [Fact]
    public void ThePick_PaintsStrokeByStroke_WithTheBrushRadius()
    {
        PickDescriptor pick = NodeRegistry.CreateDefault().Nodes.Single(d => d.NodeType == typeof(DrawMaskNode)).Pick!;
        var node = new DrawMaskNode { BrushRadius = 7 };

        pick.AddStroke(node, new MaskStroke(false, pick.BrushRadius(node), [(1, 2), (3, 4)]));
        pick.AddStroke(node, new MaskStroke(true, 2, [(5, 5)]));

        Assert.Equal(PickShape.Strokes, pick.Shape);
        Assert.Equal("+7: 1,2 3,4; -2: 5,5", node.Strokes);
        Assert.Empty(pick.Read(node)); // no markers: the mask itself is shown
        Assert.Throws<InvalidOperationException>(() => pick.Write(node, []));
    }
}
