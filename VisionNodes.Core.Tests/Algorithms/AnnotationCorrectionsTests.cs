using OpenCvSharp;
using VisionNodes.Core.Algorithms;
using VisionNodes.Core.Batch;

namespace VisionNodes.Core.Tests.Algorithms;

public sealed class AnnotationCorrectionsTests
{
    private static readonly Size ImageSize = new(60, 40);
    private static readonly AnnotationBox Left = new(5, 5, 10, 10);   // label 1 of the map below
    private static readonly AnnotationBox Right = new(30, 10, 20, 20); // label 2

    /// <summary>A label map with two square objects: label 1 left, label 2 right.</summary>
    private static Mat TwoObjects()
    {
        var map = new Mat(ImageSize, MatType.CV_32SC1, Scalar.All(0));
        map[Left.ToRect()].SetTo(Scalar.All(1));
        map[Right.ToRect()].SetTo(Scalar.All(2));
        return map;
    }

    private static IReadOnlyList<ClassedObject> Objects(LabelLayers layers) =>
        Annotations.Extract(layers.Maps, layers.Classes, polygons: false);

    [Fact]
    public void NoCorrections_LendTheMapsAsTheyAre()
    {
        using Mat map = TwoObjects();
        using LabelLayers layers = AnnotationCorrections.Apply([map], correction: null, ImageSize);

        Assert.Same(map, layers.Maps[0]); // nothing copied
    }

    [Fact]
    public void ARemovedObject_IsGone_AndTheOriginalMapIsUntouched()
    {
        using Mat map = TwoObjects();
        // The box is 1 px off: an object is recognised by overlap, not by an exact box.
        var correction = new ItemCorrection("a", [new ObjectEdit(0, Left with { X = 6 }, Removed: true)], []);

        using (LabelLayers layers = AnnotationCorrections.Apply([map], correction, ImageSize))
        {
            Assert.Equal(Right.ToRect(), Assert.Single(Objects(layers)).Object.Box);
        }
        Assert.Equal(2, LabelRegions.Find(map).Count); // borrowed from the cache: never changed
    }

    [Fact]
    public void AReclassedObject_KeepsItsShape_InTheOtherClass()
    {
        using Mat map = TwoObjects();
        var correction = new ItemCorrection("a", [new ObjectEdit(0, Right, NewClass: 1)], []);

        using LabelLayers layers = AnnotationCorrections.Apply([map, null], correction, ImageSize);

        IReadOnlyList<ClassedObject> objects = Objects(layers);
        ClassedObject moved = Assert.Single(objects, o => o.Class == 1);
        Assert.Equal(Right.ToRect(), moved.Object.Box);
        Assert.Equal(400, moved.Object.Area);
        Assert.Single(objects, o => o.Class == 0);
    }

    [Fact]
    public void AMovedObject_BecomesItsNewBox()
    {
        using Mat map = TwoObjects();
        var box = new AnnotationBox(1, 20, 8, 15);
        var correction = new ItemCorrection("a", [new ObjectEdit(0, Left, NewBox: box)], []);

        using LabelLayers layers = AnnotationCorrections.Apply([map], correction, ImageSize);

        Assert.Equal([box.ToRect(), Right.ToRect()], Objects(layers).Select(o => o.Object.Box).Order(RectOrder).ToList());
    }

    [Fact]
    public void AnAddedBox_OverAFoundObject_DoesNotCutIt()
    {
        // One label map cannot hold overlapping objects: the added box goes into a layer of its own.
        using Mat map = TwoObjects();
        var added = new AnnotationBox(25, 5, 30, 30); // covers the right object completely
        var correction = new ItemCorrection("a", [], [new AddedObject(0, added), new AddedObject(0, new AnnotationBox(-5, -5, 8, 8))]);

        using LabelLayers layers = AnnotationCorrections.Apply([map], correction, ImageSize);

        IReadOnlyList<Rect> boxes = Objects(layers).Select(o => o.Object.Box).Order(RectOrder).ToList();
        // The left, the right (whole), the added one, and the box half outside the picture clipped to it.
        Assert.Equal([new Rect(0, 0, 3, 3), Left.ToRect(), added.ToRect() & new Rect(0, 0, 60, 40), Right.ToRect()], boxes);
    }

    [Fact]
    public void AnEditOfAnObjectThePipelineNoLongerFinds_ChangesNothing()
    {
        using Mat map = TwoObjects();
        var correction = new ItemCorrection("a", [new ObjectEdit(0, new AnnotationBox(40, 0, 5, 5), Removed: true)], []);

        using LabelLayers layers = AnnotationCorrections.Apply([map], correction, ImageSize);

        Assert.Equal(2, Objects(layers).Count);
    }

    [Fact]
    public void Json_RoundTrips_AndAnEmptyItemIsNotKept()
    {
        AnnotationCorrections corrections = AnnotationCorrections.None
            .With(new ItemCorrection("clip_0010", [new ObjectEdit(1, Left, NewClass: 0, NewBox: Right)], [new AddedObject(0, Right)],
                Reviewed: true))
            .With(new ItemCorrection("clip_0020", [], [], Excluded: true))
            .With(ItemCorrection.Empty("clip_0030"));

        AnnotationCorrections again = AnnotationCorrections.Parse(corrections.ToJson());

        Assert.Equal(2, again.Items.Count);
        ItemCorrection item = again.Find("CLIP_0010")!; // file names: case does not matter
        Assert.Equal(new ObjectEdit(1, Left, NewClass: 0, NewBox: Right), Assert.Single(item.Edits));
        Assert.Equal(new AddedObject(0, Right), Assert.Single(item.Added));
        Assert.True(item.Reviewed);
        Assert.True(again.Find("clip_0020")!.Excluded);
        Assert.Equal((1, 1, 2), (again.ReviewedCount, again.ExcludedCount, again.EditCount));
        Assert.Equal("", AnnotationCorrections.None.ToJson());
        Assert.Empty(AnnotationCorrections.Parse("{ damaged").Items); // a damaged project still opens
    }

    // ---- editing in the review ----

    private static readonly IReadOnlyList<ClassedObject> Found =
    [
        new(0, new AnnotatedObject(Left.ToRect(), 100, [])),
        new(0, new AnnotatedObject(Right.ToRect(), 400, []))
    ];

    [Fact]
    public void Review_RemoveAndRestore_ChangeAndChangeBack_LeaveNothingStored()
    {
        ItemCorrection correction = ItemCorrection.Empty("a");
        ReviewObject left = DatasetReview.Describe(Found, correction)[0];

        correction = DatasetReview.ToggleRemoved(correction, left);
        ReviewObject removed = DatasetReview.Describe(Found, correction)[0];
        Assert.Equal(ReviewObjectKind.Removed, removed.Kind);
        correction = DatasetReview.ToggleRemoved(correction, removed);
        Assert.Empty(correction.Edits);

        correction = DatasetReview.SetClass(correction, left, 1);
        ReviewObject changed = DatasetReview.Describe(Found, correction)[0];
        Assert.Equal((ReviewObjectKind.Changed, 1), (changed.Kind, changed.Class));
        Assert.Equal(new ObjectEdit(0, Left, NewClass: 1), Assert.Single(correction.Edits)); // the shape is kept (no box)
        correction = DatasetReview.SetClass(correction, changed, 0);
        Assert.Empty(correction.Edits); // back to what was found
    }

    [Fact]
    public void Review_AnAddedBox_CanBeMovedReclassedAndRemoved()
    {
        ItemCorrection correction = DatasetReview.Add(ItemCorrection.Empty("a"), 0, new AnnotationBox(1, 1, 4, 4));
        ReviewObject added = DatasetReview.Describe(Found, correction)[^1];
        Assert.Equal(ReviewObjectKind.Added, added.Kind);

        correction = DatasetReview.SetBox(correction, added, new AnnotationBox(2, 2, 6, 6));
        correction = DatasetReview.SetClass(correction, DatasetReview.Describe(Found, correction)[^1], 1);
        Assert.Equal(new AddedObject(1, new AnnotationBox(2, 2, 6, 6)), Assert.Single(correction.Added));

        correction = DatasetReview.ToggleRemoved(correction, DatasetReview.Describe(Found, correction)[^1]);
        Assert.Empty(correction.Added);
    }

    private static readonly Comparer<Rect> RectOrder = Comparer<Rect>.Create((a, b) => (a.X, a.Y).CompareTo((b.X, b.Y)));
}
