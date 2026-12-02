using OpenCvSharp;
using VisionNodes.Core.Algorithms;

namespace VisionNodes.Core.Tests.Algorithms;

public class MaskComponentsTests
{
    /// <summary>Two separate white squares on black, plus a third one touching the first only at a corner.</summary>
    private static Mat TwoObjects()
    {
        var mask = new Mat(20, 40, MatType.CV_8UC1, Scalar.All(0));
        Cv2.Rectangle(mask, new Rect(2, 2, 6, 6), Scalar.All(255), -1);   // object A: 2..7
        Cv2.Rectangle(mask, new Rect(8, 8, 4, 4), Scalar.All(255), -1);   // touches A diagonally at (7,7)-(8,8)
        Cv2.Rectangle(mask, new Rect(25, 5, 8, 8), Scalar.All(255), -1);  // object B, far away
        return mask;
    }

    [Fact]
    public void ClickInAnObject_FindsThePointsInsideIt()
    {
        using Mat mask = TwoObjects();
        (int, int)[] points = [(3, 3), (30, 10), (10, 10), (20, 15)]; // A, B, A's diagonal neighbour, background

        // 8-connected: the diagonally touching square belongs to A's object.
        Assert.Equal([0, 2], MaskComponents.PointsInComponentAt(mask, 5, 5, points));
        Assert.Equal([1], MaskComponents.PointsInComponentAt(mask, 26, 6, points));
    }

    [Fact]
    public void ClickOnBackgroundOrOutside_FindsNothing()
    {
        using Mat mask = TwoObjects();
        (int, int)[] points = [(3, 3)];

        Assert.Empty(MaskComponents.PointsInComponentAt(mask, 15, 2, points));
        Assert.Empty(MaskComponents.PointsInComponentAt(mask, -1, 5, points));
    }
}
