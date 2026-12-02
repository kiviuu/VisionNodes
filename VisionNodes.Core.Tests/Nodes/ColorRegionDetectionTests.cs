using OpenCvSharp;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.Color;
using VisionNodes.Core.Nodes.Detection;
using VisionNodes.Core.Nodes.Morphology;
using VisionNodes.Core.Nodes.Segmentation;
using static VisionNodes.Core.Tests.Nodes.NodeHarness;

namespace VisionNodes.Core.Tests.Nodes;

public class ColorRegionDetectionTests
{
    /// <summary>One row of BGR pixels: red, green, blue.</summary>
    private static Mat RedGreenBlue()
    {
        var image = new Mat(1, 3, MatType.CV_8UC3);
        image.Set(0, 0, new Vec3b(0, 0, 255));
        image.Set(0, 1, new Vec3b(0, 255, 0));
        image.Set(0, 2, new Vec3b(255, 0, 0));
        return image;
    }

    // ---- colour ----

    [Fact]
    public void ColorSpace_Hsv_OfPureColours()
    {
        using Mat image = RedGreenBlue();
        var node = new ColorSpaceNode { Space = ColorSpace.Hsv };

        using EvaluationCache cache = Run(node, image, PortType.Image);
        Mat hsv = cache.GetImage(node.Id, ColorSpaceNode.OutputPort)!;

        // OpenCV's 8-bit hue is degrees / 2: red 0, green 60, blue 120.
        Assert.Equal(new Vec3b(0, 255, 255), hsv.At<Vec3b>(0, 0));
        Assert.Equal(new Vec3b(60, 255, 255), hsv.At<Vec3b>(0, 1));
        Assert.Equal(new Vec3b(120, 255, 255), hsv.At<Vec3b>(0, 2));
    }

    [Fact]
    public void SplitThenMerge_GivesTheSameImage()
    {
        using Mat image = RedGreenBlue();
        var graph = new Graph();
        var source = graph.AddNode(new MatSourceNode(PortType.Image, image));
        var split = graph.AddNode(new SplitChannelsNode());
        var merge = graph.AddNode(new MergeChannelsNode());
        graph.Connect(source.Id, "out", split.Id, SplitChannelsNode.InputPort);
        for (int i = 0; i < 3; i++)
        {
            graph.Connect(split.Id, SplitChannelsNode.OutputPorts[i], merge.Id, MergeChannelsNode.InputPorts[i]);
        }

        using EvaluationCache cache = GraphEvaluator.Evaluate(graph);

        // Channel 3 = R: red pixel 255, green and blue pixels 0.
        Assert.Equal(new byte[] { 255, 0, 0 }, Pixels(cache.GetImage(split.Id, SplitChannelsNode.OutputPorts[2])!));
        // Largest difference between any two pixel values (NORM_INF): 0 = identical colour images.
        Assert.Equal(0, Cv2.Norm(image, cache.GetImage(merge.Id, MergeChannelsNode.OutputPort)!, NormTypes.INF));
    }

    [Theory]
    [InlineData(170, 10, new byte[] { 255, 0, 0 })] // min above max: hue wraps around -> red
    [InlineData(50, 70, new byte[] { 0, 255, 0 })]  // green
    public void ColorThreshold_Hue(int min, int max, byte[] expected)
    {
        using Mat image = RedGreenBlue();
        var node = new ColorThresholdNode { Space = ColorSpace.Hsv, Min1 = min, Max1 = max };

        using EvaluationCache cache = Run(node, image, PortType.Image);

        Assert.Equal(expected, Pixels(cache.GetImage(node.Id, ColorThresholdNode.OutputPort)!));
    }

    // ---- region segmentation ----

    /// <summary>Three vertical bands: gray 20 | 120 | 220, 10 columns each.</summary>
    private static Mat ThreeBands()
    {
        var image = new Mat(10, 30, MatType.CV_8UC1, Scalar.All(20));
        Cv2.Rectangle(image, new Rect(10, 0, 10, 10), Scalar.All(120), -1);
        Cv2.Rectangle(image, new Rect(20, 0, 10, 10), Scalar.All(220), -1);
        return image;
    }

    [Fact]
    public void KMeans_ClustersAreNumberedByBrightness_AndRepeatable()
    {
        using Mat image = ThreeBands();
        var first = new KMeansNode { Clusters = 3 };
        var second = new KMeansNode { Clusters = 3 };

        using EvaluationCache a = Run(first, image, PortType.GrayImage);
        using EvaluationCache b = Run(second, image, PortType.GrayImage);
        Mat labels = a.GetImage(first.Id, KMeansNode.LabelsPort)!;

        Assert.Equal((1, 2, 3), (labels.At<int>(5, 5), labels.At<int>(5, 15), labels.At<int>(5, 25)));
        Assert.Equal(Pixels(image), Pixels(a.GetImage(first.Id, KMeansNode.PosterizedPort)!)); // centres = the band values
        labels.GetArray(out int[] firstRun);
        b.GetImage(second.Id, KMeansNode.LabelsPort)!.GetArray(out int[] secondRun);
        Assert.Equal(firstRun, secondRun); // same result again
    }

    [Fact]
    public void RegionGrowing_StaysInTheSimilarRegion()
    {
        using Mat image = ThreeBands();
        var node = new RegionGrowingNode { Seeds = "12,3", Tolerance = 10 };

        using EvaluationCache cache = Run(node, image, PortType.GrayImage);
        Mat region = cache.GetImage(node.Id, RegionGrowingNode.OutputPort)!;

        Assert.Equal(100, Cv2.CountNonZero(region)); // exactly the middle band
        Assert.Equal(255, region.At<byte>(5, 15));
    }

    [Fact]
    public void RegionGrowing_SeveralSeeds_GiveTheUnionOfTheirRegions()
    {
        using Mat image = ThreeBands();
        // Middle band (120) + right band (220); the third seed lies inside the middle band again.
        var node = new RegionGrowingNode { Seeds = "12,3; 25,5; 15, 8", Tolerance = 10 };

        using EvaluationCache cache = Run(node, image, PortType.GrayImage);
        Mat region = cache.GetImage(node.Id, RegionGrowingNode.OutputPort)!;

        Assert.Equal(200, Cv2.CountNonZero(region));
        Assert.Equal(0, region.At<byte>(5, 5)); // the left band has no seed
    }

    [Theory]
    [InlineData("", "No seed yet")]                 // a new node: asks for a click
    [InlineData("12,3; 25;5", "is not a point")]    // a typo: ';' instead of ','
    [InlineData("12,3; 99,1", "outside the image")] // the image is 30 x 10
    public void RegionGrowing_MissingOrBadSeeds_FailWithMessage(string seeds, string message)
    {
        using Mat image = ThreeBands();
        var node = new RegionGrowingNode { Seeds = seeds };

        using EvaluationCache cache = RunUnchecked(node, ("in", image, PortType.GrayImage));

        Assert.Contains(message, cache.GetOutcome(node.Id)?.Message);
    }

    [Fact]
    public void FillHoles_FillsTheHoleOfARing()
    {
        using var ring = new Mat(20, 20, MatType.CV_8UC1, Scalar.All(0));
        Cv2.Rectangle(ring, new Rect(2, 2, 16, 16), Scalar.All(255), -1);
        Cv2.Rectangle(ring, new Rect(6, 6, 8, 8), Scalar.All(0), -1);
        var node = new FillHolesNode();

        using EvaluationCache cache = Run(node, ring, PortType.BinaryMask);

        Assert.Equal(16 * 16, Cv2.CountNonZero(cache.GetImage(node.Id, FillHolesNode.OutputPort)!));
    }

    [Fact]
    public void GrabCut_SeparatesAColouredObjectFromTheBackground()
    {
        using var image = new Mat(120, 120, MatType.CV_8UC3, new Scalar(128, 128, 128));
        Cv2.Circle(image, new Point(60, 60), 30, new Scalar(0, 0, 220), -1);
        var node = new GrabCutNode(); // automatic box: the image minus a 10 % margin

        using EvaluationCache cache = Run(node, image, PortType.Image);
        Mat mask = cache.GetImage(node.Id, GrabCutNode.OutputPort)!;

        Assert.Equal(255, mask.At<byte>(60, 60)); // inside the disc
        Assert.Equal(0, mask.At<byte>(20, 20));   // background inside the box
        Assert.Equal(0, mask.At<byte>(2, 2));     // outside the box: background by definition
    }

    // ---- detection ----

    [Fact]
    public void HoughLines_FindsAHorizontalSegment()
    {
        using var edges = new Mat(100, 150, MatType.CV_8UC1, Scalar.All(0));
        Cv2.Line(edges, new Point(20, 50), new Point(120, 50), Scalar.All(255));
        var node = new HoughLinesNode { Votes = 30, MinLength = 50 };

        using EvaluationCache cache = Run(node,
            (HoughLinesNode.EdgesPort, edges, PortType.BinaryMask), (HoughLinesNode.ImagePort, edges, PortType.GrayImage));
        MeasurementTable lines = cache.GetTable(node.Id, HoughLinesNode.TablePort)!;

        Assert.NotEmpty(lines.Rows);
        Assert.InRange(lines.Rows[0][lines.IndexOf("Angle")], -1, 1);
        Assert.InRange(lines.Rows[0][lines.IndexOf("Length")], 95, 101);
    }

    [Fact]
    public void HoughCircles_FindsADisc()
    {
        using var image = new Mat(120, 120, MatType.CV_8UC1, Scalar.All(0));
        Cv2.Circle(image, new Point(60, 60), 30, Scalar.All(255), -1);
        // As in a real pipeline: a light blur first (HoughCircles is sensitive to hard, noisy edges).
        Cv2.GaussianBlur(image, image, new Size(5, 5), 1.5);
        var node = new HoughCirclesNode { Votes = 15, MinRadius = 20, MaxRadius = 40 };

        using EvaluationCache cache = Run(node, image, PortType.GrayImage);
        MeasurementTable circles = cache.GetTable(node.Id, HoughCirclesNode.TablePort)!;

        Assert.NotEmpty(circles.Rows);
        Assert.InRange(circles.Rows[0][0], 57, 63);  // X
        Assert.InRange(circles.Rows[0][1], 57, 63);  // Y
        // The gradient method estimates the radius from edge votes: a few pixels off is normal.
        Assert.InRange(circles.Rows[0][2], 26, 34);
    }

    [Fact]
    public void Corners_OfASquare()
    {
        using var image = new Mat(100, 100, MatType.CV_8UC1, Scalar.All(0));
        Cv2.Rectangle(image, new Rect(30, 30, 40, 40), Scalar.All(255), -1);
        var node = new CornersNode();

        using EvaluationCache cache = Run(node, image, PortType.GrayImage);
        MeasurementTable corners = cache.GetTable(node.Id, CornersNode.TablePort)!;

        Assert.Equal(4, corners.Rows.Count);
        Assert.All(corners.Rows, row =>
        {
            Assert.True(Math.Abs(row[0] - 30) < 3 || Math.Abs(row[0] - 69) < 3, $"x {row[0]}");
            Assert.True(Math.Abs(row[1] - 30) < 3 || Math.Abs(row[1] - 69) < 3, $"y {row[1]}");
        });
    }

    [Fact]
    public void TemplateMatching_FindsTheCutOutPiece()
    {
        using Mat image = NoisyBimodal(seed: 7, size: 100);
        using var piece = new Mat(image, new Rect(30, 40, 20, 15));
        using Mat template = piece.Clone();
        var node = new TemplateMatchNode();

        using EvaluationCache cache = Run(node,
            (TemplateMatchNode.ImagePort, image, PortType.GrayImage), (TemplateMatchNode.TemplatePort, template, PortType.GrayImage));
        MeasurementTable matches = cache.GetTable(node.Id, TemplateMatchNode.TablePort)!;

        Assert.InRange(cache.GetNumber(node.Id, TemplateMatchNode.BestPort)!.Value, 0.99, 1.0);
        Assert.Equal((30.0, 40.0), (matches.Rows[0][0], matches.Rows[0][1]));
    }
}
