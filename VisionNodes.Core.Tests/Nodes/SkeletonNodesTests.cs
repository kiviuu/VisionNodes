using OpenCvSharp;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.Morphology;
using static VisionNodes.Core.Tests.Nodes.NodeHarness;

namespace VisionNodes.Core.Tests.Nodes;

public class SkeletonNodesTests
{
    private static Mat Mask(int rows, int cols, params Rect[] whiteRects)
    {
        var mask = new Mat(rows, cols, MatType.CV_8UC1, Scalar.All(0));
        foreach (Rect rect in whiteRects)
        {
            Cv2.Rectangle(mask, rect, Scalar.All(255), thickness: -1);
        }
        return mask;
    }

    private static Mat RunAndGet(Node node, Mat input, out EvaluationCache cache)
    {
        cache = Run(node, input, PortType.BinaryMask);
        return cache.GetImage(node.Id, "out")!;
    }

    // ---- thinning ----

    [Theory]
    [InlineData(ThinningMethod.ZhangSuen)]
    [InlineData(ThinningMethod.GuoHall)]
    public void Thinning_ThickBar_BecomesOnePixelWideLineInsideTheBar(ThinningMethod method)
    {
        // A 7-pixel-thick horizontal bar.
        using Mat bar = Mask(20, 40, new Rect(5, 6, 30, 7));

        Mat skeleton = RunAndGet(new ThinningNode { Method = method }, bar, out EvaluationCache cache);
        using (cache)
        {
            // Away from the bar's ends every column contains exactly one skeleton pixel.
            // Reduce collapses the image to ONE row holding the sum of each column (one OpenCV call
            // instead of a Mat per column); a single white pixel sums to 255.
            using var columnSums = new Mat();
            Cv2.Reduce(skeleton, columnSums, ReduceDimension.Row, ReduceTypes.Sum, MatType.CV_32S);
            columnSums.GetArray(out int[] sums);
            Assert.All(sums[12..28], sum => Assert.Equal(255, sum));

            // ...and the skeleton never leaves the original object.
            using var outside = new Mat();
            using var notBar = new Mat();
            Cv2.BitwiseNot(bar, notBar);
            Cv2.BitwiseAnd(skeleton, notBar, outside);
            Assert.Equal(0, Cv2.CountNonZero(outside));
        }
    }

    // ---- hit-or-miss ----

    [Fact]
    public void IsolatedPoints_FindsOnlyLonePixels()
    {
        using Mat image = Mask(10, 10, new Rect(2, 2, 1, 1), new Rect(6, 6, 2, 2));

        Mat result = RunAndGet(new HitOrMissNode { Pattern = HitOrMissPattern.IsolatedPoints }, image, out EvaluationCache cache);
        using (cache)
        {
            Assert.Equal(1, Cv2.CountNonZero(result));
            Assert.Equal(255, result.At<byte>(2, 2));
        }
    }

    [Fact]
    public void EndPoints_OfAStraightLine_AreItsTwoEnds()
    {
        using Mat line = Mask(10, 20, new Rect(3, 5, 10, 1)); // x = 3..12, y = 5

        Mat result = RunAndGet(new HitOrMissNode { Pattern = HitOrMissPattern.EndPoints }, line, out EvaluationCache cache);
        using (cache)
        {
            Assert.Equal(2, Cv2.CountNonZero(result));
            Assert.Equal(255, result.At<byte>(5, 3));
            Assert.Equal(255, result.At<byte>(5, 12));
        }
    }

    [Fact]
    public void BranchPoints_OfAT_AreOnlyTheJunction()
    {
        // A horizontal line (y = 5, x = 3..15) with a vertical one going down from x = 9: three lines meet at (9, 5).
        using Mat t = Mask(14, 20, new Rect(3, 5, 13, 1), new Rect(9, 6, 1, 7));

        Mat result = RunAndGet(new HitOrMissNode { Pattern = HitOrMissPattern.BranchPoints }, t, out EvaluationCache cache);
        using (cache)
        {
            // Its neighbours (8, 5) and (10, 5) touch the vertical line too, but as ONE line with their other
            // neighbour next to it - crossing number 2, no fork.
            Assert.Equal(1, Cv2.CountNonZero(result));
            Assert.Equal(255, result.At<byte>(5, 9));
        }
    }

    [Fact]
    public void BranchPoints_ANotFork_WhereAPixelOfAStaircaseHasThreeNeighbours()
    {
        // A 4-connected staircase: (3,5) (4,5) (4,4) (5,4) (5,3) (6,3) - pixel (4,5) has the neighbours (3,5), (4,4)
        // and (5,4), three of them, yet it lies on one line: counting neighbours would call it a fork.
        using Mat stairs = Mask(10, 10, new Rect(3, 5, 2, 1), new Rect(4, 4, 2, 1), new Rect(5, 3, 2, 1));

        Mat result = RunAndGet(new HitOrMissNode { Pattern = HitOrMissPattern.BranchPoints }, stairs, out EvaluationCache cache);
        using (cache)
        {
            Assert.Equal(0, Cv2.CountNonZero(result));
        }
    }

    [Theory]
    [InlineData(false, 1)] // the template describes only the LEFT end of a horizontal line
    [InlineData(true, 2)]  // rotated by 180 degrees it also matches the right end
    public void CustomKernel_WithAndWithoutRotations(bool rotations, int expectedMatches)
    {
        using Mat line = Mask(10, 20, new Rect(3, 5, 10, 1));
        var node = new HitOrMissNode
        {
            Pattern = HitOrMissPattern.Custom,
            CustomKernel = "-1 -1 -1, -1 1 1, -1 -1 -1",
            Rotations = rotations
        };

        Mat result = RunAndGet(node, line, out EvaluationCache cache);
        using (cache)
        {
            Assert.Equal(expectedMatches, Cv2.CountNonZero(result));
        }
    }

    [Theory]
    [InlineData("1 0 1; 1 0")]         // rows of different length
    [InlineData("1 0 0 0 1 0 0 0 2")]  // 2 is not allowed
    [InlineData("1 0 0 1")]            // 2x2: even size has no centre
    [InlineData("")]                   // nothing typed
    public void InvalidCustomKernel_FailsWithMessage(string kernel)
    {
        using Mat image = Mask(10, 10, new Rect(2, 2, 3, 3));
        var graph = new Graph();
        var source = graph.AddNode(new MatSourceNode(PortType.BinaryMask, image));
        var node = graph.AddNode(new HitOrMissNode { Pattern = HitOrMissPattern.Custom, CustomKernel = kernel });
        graph.Connect(source.Id, "out", node.Id, HitOrMissNode.InputPort);

        using EvaluationCache cache = GraphEvaluator.Evaluate(graph);

        NodeOutcome? outcome = cache.GetOutcome(node.Id);
        Assert.Equal(NodeStatus.Failed, outcome?.Status);
        Assert.Contains("Custom kernel", outcome?.Message);
    }
}
