using System.Text.Json;
using System.Text.Json.Serialization;
using OpenCvSharp;

namespace VisionNodes.Core.Algorithms;

/// <summary>A box in image pixels, as stored in a project (OpenCV's Rect has no stable JSON form).</summary>
public readonly record struct AnnotationBox(int X, int Y, int Width, int Height)
{
    public static AnnotationBox From(Rect rect) => new(rect.X, rect.Y, rect.Width, rect.Height);

    public Rect ToRect() => new(X, Y, Width, Height);

    /// <summary>Intersection over union: 1 = the same box, 0 = no overlap.</summary>
    public double Overlap(AnnotationBox other)
    {
        Rect a = ToRect(), b = other.ToRect();
        Rect common = a & b;
        double intersection = (double)common.Width * common.Height;
        double union = (double)a.Width * a.Height + (double)b.Width * b.Height - intersection;
        return union <= 0 ? 0 : intersection / union;
    }
}

/// <summary>
/// What the user did to ONE object the pipeline found: removed it, or gave it another class and / or another box.
/// The object is recognised by its class and box (see <see cref="AnnotationCorrections.MinOverlap"/>).
/// </summary>
/// <param name="NewClass">Another class, or null to keep it.</param>
/// <param name="NewBox">Another box (moved / resized), or null to keep the object's own shape.</param>
public sealed record ObjectEdit(int Class, AnnotationBox Box, bool Removed = false, int? NewClass = null,
    AnnotationBox? NewBox = null);

/// <summary>An object the user drew: a box of a class.</summary>
public sealed record AddedObject(int Class, AnnotationBox Box);

/// <summary>Everything corrected for one item of the batch (one image or video frame), by the item's file name.</summary>
/// <param name="Excluded">The item is left out of the data set (a bad frame).</param>
/// <param name="Reviewed">The user looked at it (the review window's progress and filter).</param>
public sealed record ItemCorrection(string Item, IReadOnlyList<ObjectEdit> Edits, IReadOnlyList<AddedObject> Added,
    bool Excluded = false, bool Reviewed = false)
{
    public static ItemCorrection Empty(string item) => new(item, [], []);

    /// <summary>Nothing to store: no edit, not excluded, not reviewed.</summary>
    [JsonIgnore]
    public bool IsEmpty => Edits.Count == 0 && Added.Count == 0 && !Excluded && !Reviewed;

    /// <summary>The objects themselves change (not only the flags).</summary>
    [JsonIgnore]
    public bool ChangesObjects => Edits.Count > 0 || Added.Count > 0;
}

/// <summary>
/// The manual corrections of a Dataset node's annotations, per batch item (its file name without extension, the
/// name the data set gives it): objects removed, re-classed, moved or resized, objects added, items left out.
/// Immutable: every change gives a new value - the node stores it as one JSON parameter (saved with the project,
/// one undo step per edit).
/// </summary>
/// <remarks>
/// <para>
/// Applied to the LABEL MAPS before anything is written (<see cref="Apply"/>): augmentation, YOLO and COCO, boxes and
/// polygons then work on the corrected objects without knowing about corrections at all - an augmented copy gets
/// the corrected annotation too.
/// </para>
/// <para>
/// Corrections refer to what the pipeline finds, not to fixed label numbers: an edited object is found again by its
/// class and box (overlap at least <see cref="MinOverlap"/>), so they survive small changes of the pipeline (a box a
/// few pixels off). An object the pipeline no longer finds simply has nothing to correct.
/// </para>
/// </remarks>
public sealed class AnnotationCorrections
{
    /// <summary>How much a found object must overlap an edited one (intersection over union) to be "that object".</summary>
    public const double MinOverlap = 0.5;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault
    };

    private readonly Dictionary<string, ItemCorrection> _items;

    private AnnotationCorrections(Dictionary<string, ItemCorrection> items) => _items = items;

    public static AnnotationCorrections None { get; } = new(new Dictionary<string, ItemCorrection>(StringComparer.OrdinalIgnoreCase));

    /// <summary>The corrected items (those with anything stored).</summary>
    public IReadOnlyCollection<ItemCorrection> Items => _items.Values;

    public int ReviewedCount => _items.Values.Count(i => i.Reviewed);

    public int ExcludedCount => _items.Values.Count(i => i.Excluded);

    /// <summary>Objects removed, changed or added, over all items.</summary>
    public int EditCount => _items.Values.Sum(i => i.Edits.Count + i.Added.Count);

    /// <summary>The corrections of one item (case does not matter, like file names on Windows), or null.</summary>
    public ItemCorrection? Find(string item) => _items.GetValueOrDefault(item);

    /// <summary>A copy with the item's corrections replaced (an empty one is removed).</summary>
    public AnnotationCorrections With(ItemCorrection item)
    {
        var items = new Dictionary<string, ItemCorrection>(_items, StringComparer.OrdinalIgnoreCase);
        if (item.IsEmpty)
        {
            items.Remove(item.Item);
        }
        else
        {
            items[item.Item] = item;
        }
        return new AnnotationCorrections(items);
    }

    /// <summary>Reads the stored JSON; empty or damaged text gives no corrections (a damaged project still opens).</summary>
    public static AnnotationCorrections Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return None;
        }
        try
        {
            List<ItemCorrection> items = JsonSerializer.Deserialize<List<ItemCorrection>>(json, Json) ?? [];
            return new AnnotationCorrections(items
                .Where(i => !string.IsNullOrEmpty(i.Item))
                .Select(i => i with { Edits = i.Edits ?? [], Added = i.Added ?? [] })
                .GroupBy(i => i.Item, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Last(), StringComparer.OrdinalIgnoreCase));
        }
        catch (JsonException)
        {
            return None;
        }
    }

    /// <summary>The JSON stored in the node: items sorted by name, so a project file changes only where they did.</summary>
    public string ToJson() => _items.Count == 0
        ? ""
        : JsonSerializer.Serialize(_items.Values.OrderBy(i => i.Item, StringComparer.OrdinalIgnoreCase).ToList(), Json);

    /// <summary>
    /// The label maps of one item with its corrections applied, as LAYERS: the class maps (copied when anything
    /// changes) and, after them, extra maps for the objects the user moved, re-classed or added - each with its class.
    /// </summary>
    /// <param name="labelsPerClass">One label map (CV_32SC1) per class, null = none. Only read, never changed.</param>
    /// <param name="size">The image's size: added boxes are clipped to it.</param>
    /// <remarks>
    /// Why extra layers instead of drawing into the class map: one label map cannot hold two OVERLAPPING objects (a
    /// pixel has one label). An added box over a found object of the same class would cut that object. A new object
    /// goes into the first extra layer of its class where its pixels are still free, else into a new layer - usually
    /// one per class. A re-classed object keeps its exact shape (its pixels move to the other class); a moved or
    /// resized one becomes its new box.
    /// </remarks>
    public static LabelLayers Apply(IReadOnlyList<Mat?> labelsPerClass, ItemCorrection? correction, Size size)
    {
        if (correction is not { ChangesObjects: true })
        {
            return LabelLayers.Borrowed(labelsPerClass);
        }
        var maps = labelsPerClass.Select(map => map?.Clone()).ToList();
        var classes = Enumerable.Range(0, maps.Count).ToList();
        int originalCount = maps.Count;
        var layers = new LabelLayers(maps, classes, owned: true);
        try
        {
            // The found objects BEFORE any edit: two edits must not both claim one object.
            var found = new Dictionary<int, List<LabelRegion>>();
            foreach (ObjectEdit edit in correction.Edits)
            {
                if (edit.Class < 0 || edit.Class >= originalCount || maps[edit.Class] is not { } map)
                {
                    continue;
                }
                List<LabelRegion> regions = found.TryGetValue(edit.Class, out List<LabelRegion>? known)
                    ? known
                    : found[edit.Class] = LabelRegions.Find(map).ToList();
                if (BestMatch(regions, edit.Box) is not { } match)
                {
                    continue; // the pipeline no longer finds this object: nothing to correct
                }
                regions.Remove(match);
                using Mat mask = new Mat();
                Cv2.Compare(map, new Scalar(match.Label), mask, CmpTypes.EQ);
                int newClass = edit.NewClass ?? edit.Class;
                if (!edit.Removed && newClass >= 0 && newClass < originalCount)
                {
                    if (edit.NewBox is { } box)
                    {
                        using Mat rect = RectMask(size, box);
                        AddObject(layers, newClass, rect, size);
                    }
                    else
                    {
                        AddObject(layers, newClass, mask, size); // re-classed: the same pixels, another class
                    }
                }
                map.SetTo(0, mask); // gone from where it was found
            }
            foreach (AddedObject added in correction.Added)
            {
                if (added.Class >= 0 && added.Class < originalCount)
                {
                    using Mat rect = RectMask(size, added.Box);
                    AddObject(layers, added.Class, rect, size);
                }
            }
            return layers;
        }
        catch
        {
            layers.Dispose();
            throw;
        }
    }

    private static LabelRegion? BestMatch(IEnumerable<LabelRegion> regions, AnnotationBox box)
    {
        LabelRegion? best = null;
        double bestOverlap = MinOverlap;
        foreach (LabelRegion region in regions)
        {
            double overlap = AnnotationBox.From(region.Box).Overlap(box);
            if (overlap >= bestOverlap)
            {
                best = region;
                bestOverlap = overlap;
            }
        }
        return best;
    }

    /// <summary>A 0 / 255 mask of the box, clipped to the image; empty when nothing of it is inside.</summary>
    private static Mat RectMask(Size size, AnnotationBox box)
    {
        var mask = new Mat(size, MatType.CV_8UC1, Scalar.All(0));
        Rect inside = box.ToRect() & new Rect(0, 0, size.Width, size.Height);
        if (inside.Width > 0 && inside.Height > 0)
        {
            mask[inside].SetTo(255);
        }
        return mask;
    }

    /// <summary>Puts one object (its pixels) into the first extra layer of the class where they are free.</summary>
    private static void AddObject(LabelLayers layers, int classIndex, Mat mask, Size size)
    {
        if (Cv2.CountNonZero(mask) == 0)
        {
            return; // a box completely outside the picture
        }
        using Mat taken = new Mat();
        foreach ((Mat? layer, int layerClass, bool extra) in layers.Enumerate())
        {
            if (!extra || layerClass != classIndex || layer is null)
            {
                continue;
            }
            // Free = no label of this layer under the object's pixels.
            Cv2.Compare(layer, new Scalar(0), taken, CmpTypes.NE);
            Cv2.BitwiseAnd(taken, mask, taken);
            if (Cv2.CountNonZero(taken) == 0)
            {
                Cv2.MinMaxLoc(layer, out _, out double highest);
                layer.SetTo(new Scalar(highest + 1), mask);
                return;
            }
        }
        var added = new Mat(size, MatType.CV_32SC1, Scalar.All(0));
        added.SetTo(new Scalar(1), mask);
        layers.AddExtra(added, classIndex);
    }
}

/// <summary>
/// Label maps, each with its class: the class maps first (class 0, 1...), then extra layers of corrected objects.
/// Disposing frees the maps this object owns (copies), never borrowed ones.
/// </summary>
public sealed class LabelLayers : IDisposable
{
    private readonly List<Mat?> _maps;
    private readonly List<int> _classes;
    private readonly bool _owned;
    private readonly int _classMapCount;

    internal LabelLayers(List<Mat?> maps, List<int> classes, bool owned)
    {
        _maps = maps;
        _classes = classes;
        _owned = owned;
        _classMapCount = maps.Count;
    }

    /// <summary>The maps as they came (no corrections): nothing copied, nothing to free.</summary>
    internal static LabelLayers Borrowed(IReadOnlyList<Mat?> labelsPerClass) =>
        new(labelsPerClass.ToList(), Enumerable.Range(0, labelsPerClass.Count).ToList(), owned: false);

    /// <summary>Every map (null = a class without objects), in the order of <see cref="Classes"/>.</summary>
    public IReadOnlyList<Mat?> Maps => _maps;

    /// <summary>The class of every map.</summary>
    public IReadOnlyList<int> Classes => _classes;

    internal IEnumerable<(Mat? Map, int Class, bool Extra)> Enumerate() =>
        _maps.Select((map, i) => (map, _classes[i], i >= _classMapCount)).ToList();

    internal void AddExtra(Mat map, int classIndex)
    {
        _maps.Add(map);
        _classes.Add(classIndex);
    }

    public void Dispose()
    {
        if (_owned)
        {
            foreach (Mat? map in _maps)
            {
                map?.Dispose();
            }
        }
        _maps.Clear();
    }
}
