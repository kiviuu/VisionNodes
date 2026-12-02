using OpenCvSharp;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.Geometry;

namespace VisionNodes.Core.Tests.Nodes;

public class GeometryNodesTests
{
    /// <summary>Hands out a fixed image (a fresh copy per evaluation: the cache owns it).</summary>
    private sealed class ImageNode : Node
    {
        private readonly Mat _image;

        public ImageNode(Mat image, PortType type)
        {
            _image = image;
            AddOutput("out", "Image", type);
        }

        protected override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken) =>
            _image.CopyTo(outputs.CreateImage("out"));
    }

    private static Mat Run(Node node, Mat input, PortType type = PortType.Image)
    {
        var graph = new Graph();
        var source = graph.AddNode(new ImageNode(input, type));
        graph.AddNode(node);
        Assert.True(graph.Connect(source.Id, "out", node.Id, node.Inputs[0].Id).IsSuccess);
        using EvaluationCache cache = GraphEvaluator.Evaluate(graph);
        NodeOutcome outcome = cache.GetOutcome(node.Id)!;
        Assert.True(outcome.Status == NodeStatus.Succeeded, outcome.Message);
        return cache.GetImage(node.Id, node.Outputs[0].Id)!.Clone();
    }

    private static Mat Disc()
    {
        var mask = new Mat(60, 80, MatType.CV_8UC1, Scalar.All(0));
        Cv2.Circle(mask, new Point(40, 30), 18, Scalar.All(255), -1);
        return mask;
    }

    private static bool OnlyZeroAnd255(Mat image)
    {
        using var between = new Mat();
        Cv2.InRange(image, Scalar.All(1), Scalar.All(254), between);
        return Cv2.CountNonZero(between) == 0;
    }

    public static TheoryData<string> MaskWarpers() => ["resize", "rotate", "perspective"];

    [Theory]
    [MemberData(nameof(MaskWarpers))]
    public void AMask_StaysAMask_AfterInterpolation(string which)
    {
        Node node = which switch
        {
            "resize" => new ResizeNode { Scale = 1.37, Interpolation = ResizeInterpolation.Cubic },
            "rotate" => new RotateNode { Angle = 33, Enlarge = true, Interpolation = WarpInterpolation.Lanczos },
            _ => new PerspectiveNode { Corners = "5,5; 70,8; 75,55; 3,50" }
        };
        using Mat mask = Disc();

        using Mat result = Run(node, mask, PortType.BinaryMask);

        Assert.True(OnlyZeroAnd255(result));
        Assert.True(Cv2.CountNonZero(result) > 0);
    }

    [Fact]
    public void Crop_IsClippedToTheImage_AndZeroMeansToTheEdge()
    {
        using Mat image = Disc();

        using Mat clipped = Run(new CropNode { X = 70, Y = 50, Width = 30, Height = 30 }, image);
        using Mat toEdge = Run(new CropNode { X = 10, Y = 20 }, image);

        Assert.Equal(new Size(10, 10), clipped.Size());
        Assert.Equal(new Size(70, 40), toEdge.Size());
    }

    [Fact]
    public void Resize_FitInside_KeepsTheProportions()
    {
        using Mat image = Disc(); // 80 x 60

        using Mat result = Run(new ResizeNode { Mode = ResizeMode.FitInside, Width = 40, Height = 40 }, image);

        Assert.Equal(new Size(40, 30), result.Size());
    }

    [Fact]
    public void Pad_Square_PadsTheShorterSideOnBothEnds()
    {
        using Mat image = Disc(); // 80 x 60

        using Mat result = Run(new PadNode { Mode = PadMode.Square }, image);

        Assert.Equal(new Size(80, 80), result.Size());
        Assert.Equal(0, result.At<byte>(5, 40));   // padding (top)
        Assert.Equal(255, result.At<byte>(40, 40)); // the disc's centre, moved down by 10
    }

    [Fact]
    public void Flip_Rotate90_SwapsWidthAndHeight_Exactly()
    {
        using Mat image = Disc();

        using Mat turned = Run(new FlipNode { Operation = FlipOperation.Rotate90Clockwise }, image);
        using Mat back = Run(new FlipNode { Operation = FlipOperation.Rotate90CounterClockwise }, turned);

        Assert.Equal(new Size(60, 80), turned.Size());
        Assert.Equal(0, Cv2.Norm(image, back, NormTypes.L1));
    }

    [Fact]
    public void Perspective_CornerOrder_DoesNotMatter()
    {
        using Mat image = Disc();

        using Mat a = Run(new PerspectiveNode { Corners = "5,5; 70,8; 75,55; 3,50" }, image);
        using Mat b = Run(new PerspectiveNode { Corners = "75,55; 3,50; 70,8; 5,5" }, image);

        Assert.Equal(0, Cv2.Norm(a, b, NormTypes.L1));
    }

    [Fact]
    public void Rotate_Enlarge_FitsTheWholeImage()
    {
        using Mat image = Disc(); // 80 x 60

        using Mat result = Run(new RotateNode { Angle = 90, Enlarge = true }, image);

        Assert.Equal(new Size(60, 80), result.Size());
    }
}
