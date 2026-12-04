using OpenCvSharp;
using VisionNodes.Core.Algorithms;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.IO;

namespace VisionNodes.Core.Batch;

/// <summary>What an object in the review is: as found, changed or removed by the user, or drawn by the user.</summary>
public enum ReviewObjectKind
{
    Found,
    Changed,
    Removed,
    Added
}

/// <summary>
/// One object as the review window shows it: where it is NOW (after the corrections) and what it was, so an edit can
/// find its way back into the corrections.
/// </summary>
/// <param name="Original">The object the pipeline found (its class and box); for an added one its own values.</param>
/// <param name="AddedIndex">The position in <see cref="ItemCorrection.Added"/>; -1 for a found object.</param>
public sealed record ReviewObject(ReviewObjectKind Kind, int Class, AnnotationBox Box, int OriginalClass,
    AnnotationBox Original, int AddedIndex = -1);

/// <summary>One batch item computed for the review: its picture and the objects the pipeline found in it.</summary>
public sealed class ReviewItem(BatchItem item, Mat image, IReadOnlyList<ClassedObject> found) : IDisposable
{
    public BatchItem Item { get; } = item;

    /// <summary>The item's name in the data set (the key of its corrections).</summary>
    public string Stem { get; } = DatasetExport.StemOf(item);

    /// <summary>A copy, owned by this object.</summary>
    public Mat Image { get; } = image;

    /// <summary>What the pipeline found, before any correction.</summary>
    public IReadOnlyList<ClassedObject> Found { get; } = found;

    public void Dispose() => Image.Dispose();
}

/// <summary>
/// The review of a Dataset node's annotations: the SAME items a batch run would write (same plan, same names), each
/// computed on demand, and the editing of one item's corrections - as pure functions, so the window only shows them.
/// </summary>
/// <remarks>
/// Every item is computed on a private copy of the graph, the way the batch runner does it (a source node set to the
/// item's file or frame): the editor's graph, its preview and its undo history stay untouched while you browse.
/// </remarks>
public sealed class DatasetReview
{
    private DatasetReview(BatchPlan plan, DatasetExport dataset)
    {
        Plan = plan;
        Dataset = dataset;
    }

    public BatchPlan Plan { get; }

    public DatasetExport Dataset { get; }

    public IReadOnlyList<BatchItem> Items => Plan.Items;

    /// <summary>The review of the graph's Dataset node, or null with the reason (the same checks as a batch run).</summary>
    public static DatasetReview? TryCreate(GraphSnapshot snapshot, out string? error)
    {
        BatchPlan? plan = BatchPlan.TryCreate(snapshot, out error);
        if (plan is null)
        {
            return null;
        }
        if (plan.Dataset is not { } dataset)
        {
            error = "The graph has no Dataset node: there are no annotations to review.";
            return null;
        }
        return new DatasetReview(plan, dataset);
    }

    /// <summary>Computes one item (on the calling thread - call it in the background).</summary>
    /// <exception cref="InvalidOperationException">The pipeline failed for this item (its message).</exception>
    public ReviewItem Evaluate(int index, CancellationToken cancellationToken)
    {
        BatchItem item = Items[index];
        // A video frame through the editor's own path (Preview frame); a file like the batch runner does it.
        GraphSnapshot snapshot = item.Frame is { } frame
            ? Plan.Snapshot.WithChangedNode<VideoNode>(Plan.SourceNodeId, source => source.PreviewFrame = frame)
            : Plan.Snapshot.WithChangedNode<ImageFolderNode>(Plan.SourceNodeId, source => source.BatchFile = item.SourcePath);
        snapshot = GroundTruthNode.Bind(snapshot, SourceItem.Of(item));
        using var cache = new EvaluationCache();
        GraphEvaluator.Evaluate(snapshot, cache, cancellationToken);
        if (cache.GetOutcome(Dataset.NodeId)?.Status != NodeStatus.Succeeded
            || cache.GetImage(Dataset.Image.NodeId, Dataset.Image.PortId) is not { } image)
        {
            string? failure = snapshot.Nodes
                .Where(node => cache.GetOutcome(node.Id)?.Status == NodeStatus.Failed)
                .Select(node => $"{BatchPlan.DisplayNameOf(node)}: {cache.GetOutcome(node.Id)!.Message}")
                .FirstOrDefault();
            throw new InvalidOperationException(failure ?? "The Dataset node received no image.");
        }
        var labels = Dataset.Objects.Select(o => o is { } source ? cache.GetImage(source.NodeId, source.PortId) : null).ToList();
        IReadOnlyList<ClassedObject> found = Annotations.Extract(labels, polygons: false);
        return new ReviewItem(item, image.Clone(), found); // the cache goes away with this method
    }

    // ---- the objects of an item, and editing them ----

    /// <summary>
    /// The objects to show: every found object (as found, changed or removed by an edit) and the added ones.
    /// </summary>
    public static IReadOnlyList<ReviewObject> Describe(IReadOnlyList<ClassedObject> found, ItemCorrection? correction)
    {
        var result = new List<ReviewObject>();
        var edits = (correction?.Edits ?? []).ToList();
        foreach (ClassedObject o in found)
        {
            var box = AnnotationBox.From(o.Object.Box);
            // The same matching as when writing: an edit belongs to the found object it overlaps most.
            ObjectEdit? edit = edits.Where(e => e.Class == o.Class && e.Box.Overlap(box) >= AnnotationCorrections.MinOverlap)
                .OrderByDescending(e => e.Box.Overlap(box)).FirstOrDefault();
            if (edit is null)
            {
                result.Add(new ReviewObject(ReviewObjectKind.Found, o.Class, box, o.Class, box));
                continue;
            }
            edits.Remove(edit);
            result.Add(edit.Removed
                ? new ReviewObject(ReviewObjectKind.Removed, o.Class, box, edit.Class, edit.Box)
                : new ReviewObject(ReviewObjectKind.Changed, edit.NewClass ?? o.Class, edit.NewBox ?? box, edit.Class, edit.Box));
        }
        IReadOnlyList<AddedObject> added = correction?.Added ?? [];
        for (int i = 0; i < added.Count; i++)
        {
            result.Add(new ReviewObject(ReviewObjectKind.Added, added[i].Class, added[i].Box, added[i].Class, added[i].Box, i));
        }
        return result;
    }

    /// <summary>Removes an object - or brings a removed one back (a toggle, like the window's click).</summary>
    public static ItemCorrection ToggleRemoved(ItemCorrection correction, ReviewObject target) => target.Kind switch
    {
        ReviewObjectKind.Added => correction with { Added = correction.Added.Where((_, i) => i != target.AddedIndex).ToList() },
        ReviewObjectKind.Removed => WithoutEdit(correction, target),
        _ => WithEdit(correction, target, new ObjectEdit(target.OriginalClass, target.Original, Removed: true))
    };

    /// <summary>Gives an object another class.</summary>
    public static ItemCorrection SetClass(ItemCorrection correction, ReviewObject target, int newClass) =>
        Change(correction, target, newClass, target.Box);

    /// <summary>Moves / resizes an object.</summary>
    public static ItemCorrection SetBox(ItemCorrection correction, ReviewObject target, AnnotationBox box) =>
        Change(correction, target, target.Class, box);

    /// <summary>Adds a drawn box.</summary>
    public static ItemCorrection Add(ItemCorrection correction, int classIndex, AnnotationBox box) =>
        correction with { Added = [.. correction.Added, new AddedObject(classIndex, box)] };

    private static ItemCorrection Change(ItemCorrection correction, ReviewObject target, int newClass, AnnotationBox box)
    {
        if (target.Kind == ReviewObjectKind.Added)
        {
            var added = correction.Added.ToList();
            added[target.AddedIndex] = new AddedObject(newClass, box);
            return correction with { Added = added };
        }
        if (newClass == target.OriginalClass && box == target.Original)
        {
            return WithoutEdit(correction, target); // back to what the pipeline found: nothing to store
        }
        // Only what really changed is stored: a class change keeps the object's own shape (null box).
        return WithEdit(correction, target, new ObjectEdit(target.OriginalClass, target.Original,
            NewClass: newClass != target.OriginalClass ? newClass : null,
            NewBox: box != target.Original ? box : null));
    }

    private static ItemCorrection WithEdit(ItemCorrection correction, ReviewObject target, ObjectEdit edit) =>
        correction with { Edits = [.. WithoutEdit(correction, target).Edits, edit] };

    private static ItemCorrection WithoutEdit(ItemCorrection correction, ReviewObject target) =>
        correction with
        {
            Edits = correction.Edits.Where(e => !(e.Class == target.OriginalClass && e.Box == target.Original)).ToList()
        };
}
