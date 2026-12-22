using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using OpenCvSharp;
using VisionNodes.Core.Algorithms;
using VisionNodes.Core.IO;
using VisionNodes.Core.Nodes.IO;

namespace VisionNodes.Core.Batch;

/// <summary>What one image added to the data set (kept for COCO, whose files are written at the end).</summary>
/// <param name="Copy">0 = the item itself, 1, 2... = its augmented copies.</param>
/// <param name="Objects">The annotations; empty for YOLO (already in the image's .txt file).</param>
internal sealed record DatasetEntry(int Index, int Copy, string Split, string FileName, int Width, int Height,
    IReadOnlyList<ClassedObject> Objects);

/// <summary>
/// Writes the training data set of a batch run. Layout (the one Ultralytics and most COCO tools expect):
/// <code>
/// folder/images/train/clip_0010.jpg     folder/images/val/...
/// YOLO: folder/labels/train/clip_0010.txt + folder/data.yaml
/// COCO: folder/annotations/instances_train.json, instances_val.json
/// </code>
/// </summary>
/// <remarks>
/// <para>
/// Split of the work, like the rest of the batch: everything PER ITEM (encode the image, write its .txt) runs on the
/// workers in parallel - different items never touch the same file. What is shared (the COCO JSON files, data.yaml)
/// is collected by the single consumer and written once at the end, also after a cancellation: the data set then
/// describes exactly the items that were finished.
/// </para>
/// <para>
/// Several runs into the same folder ADD to the data set - e.g. one run per video. An item replaces only the files
/// of its own name: if a previous run put it into the other split (other seed or share), those files are deleted,
/// otherwise the same image would be in train and in val. COCO files are merged: entries of the other runs stay.
/// The item's augmented copies of an earlier run go too (also when there are fewer now): a copy of an image that is
/// now in val would otherwise stay in train - the model would train on the validation image after all.
/// </para>
/// </remarks>
internal sealed class DatasetWriter
{
    private static readonly string[] Splits = [DatasetExport.Train, DatasetExport.Val];
    private static readonly string[] ImageExtensions = [".png", ".jpg", ".jpeg", ".tiff", ".tif", ".bmp"];

    private readonly DatasetExport _dataset;
    private readonly List<DatasetEntry> _entries = new();
    private readonly Dictionary<string, JsonObject?> _existingCoco = new();

    private DatasetWriter(DatasetExport dataset) => _dataset = dataset;

    /// <summary>
    /// Creates the folders and reads the existing COCO files - before the run, so a broken file is reported at once
    /// (fail fast, like a locked CSV) instead of after an hour of work.
    /// </summary>
    /// <exception cref="IOException">A folder cannot be created, or an existing COCO file is not valid JSON.</exception>
    public static DatasetWriter Open(DatasetExport dataset)
    {
        var writer = new DatasetWriter(dataset);
        if (dataset.Format == DatasetFormat.Classification)
        {
            // train/<class>/, val/<class>/: the class folders are made when their first image is written.
            foreach (string split in Splits)
            {
                Directory.CreateDirectory(Path.Combine(dataset.Folder, split));
            }
            return writer;
        }
        foreach (string split in Splits)
        {
            Directory.CreateDirectory(Path.Combine(dataset.Folder, "images", split));
            if (dataset.Format == DatasetFormat.Yolo)
            {
                Directory.CreateDirectory(Path.Combine(dataset.Folder, "labels", split));
            }
        }
        if (dataset.Format == DatasetFormat.Coco)
        {
            Directory.CreateDirectory(Path.Combine(dataset.Folder, "annotations"));
            foreach (string split in Splits)
            {
                writer._existingCoco[split] = ReadCoco(CocoPath(dataset, split));
            }
        }
        return writer;
    }

    private static string CocoPath(DatasetExport dataset, string split) =>
        Path.Combine(dataset.Folder, "annotations", $"instances_{split}.json");

    private static string LabelPath(DatasetExport dataset, string split, string stem) =>
        Path.Combine(dataset.Folder, "labels", split, stem + ".txt");

    private static JsonObject? ReadCoco(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }
        try
        {
            return JsonNode.Parse(File.ReadAllText(path)) as JsonObject
                   ?? throw new IOException($"'{path}' is not a COCO file (no JSON object).");
        }
        catch (JsonException ex)
        {
            // IOException: the batch window reports it as "Cannot run: ..." like a locked CSV.
            throw new IOException($"'{path}' is not valid JSON ({ex.Message}). Fix or delete it, or use another folder.", ex);
        }
    }

    /// <summary>
    /// One item, on a worker thread: saves the image into its split, writes its YOLO .txt, and for a training item its
    /// augmented copies. Removes first what an earlier run left of this item (other split, other format, old copies).
    /// </summary>
    /// <param name="image">Borrowed from the evaluation cache: only read.</param>
    /// <param name="labels">One label map per class (null: not connected). Borrowed from the evaluation cache: only read.</param>
    /// <returns>The item itself first, then its copies.</returns>
    public static IReadOnlyList<DatasetEntry> WriteItem(DatasetExport dataset, BatchItem item, Mat image,
        IReadOnlyList<Mat?> labels, int jpegQuality)
    {
        string split = dataset.SplitOf(item);
        string stem = DatasetExport.StemOf(item);
        ItemCorrection? correction = dataset.Corrections.Find(stem);
        if (dataset.Format == DatasetFormat.Classification)
        {
            return WriteClassified(dataset, item, split, stem, correction, image, labels, jpegQuality);
        }
        // Left out by the user: also what an earlier run wrote of it goes (with no image path to keep).
        RemoveEarlierFiles(dataset, stem, correction is { Excluded: true } ? "" : dataset.ImagePath(item));
        if (correction is { Excluded: true })
        {
            return [];
        }

        // The user's corrections become part of the label maps: augmentation and both formats see corrected objects.
        using LabelLayers layers = AnnotationCorrections.Apply(labels, correction, image.Size());
        var entries = new List<DatasetEntry> { WriteImage(dataset, item.Index, 0, split, stem, image, layers.Maps, layers.Classes, jpegQuality) };
        if (split == DatasetExport.Train && dataset.Augment is { } settings)
        {
            for (int copy = 1; copy <= dataset.Copies; copy++)
            {
                (Mat augmented, IReadOnlyList<Mat?> moved) =
                    Augmentation.Apply(image, layers.Maps, settings, CopySeed(dataset.Seed, item.Index, copy));
                try
                {
                    entries.Add(WriteImage(dataset, item.Index, copy, split, DatasetExport.CopyStem(stem, copy), augmented,
                        moved, layers.Classes, jpegQuality));
                }
                finally
                {
                    augmented.Dispose();
                    foreach (Mat? map in moved)
                    {
                        map?.Dispose();
                    }
                }
            }
        }
        return entries;
    }

    /// <summary>
    /// Classification: the image (and its augmented copies) into the folder of its class - the class with the most
    /// object pixels, after the user's corrections, or the background class. The copies keep the original's class:
    /// a flipped picture of fire is still fire, even when the shift moved a small object out of it.
    /// </summary>
    private static IReadOnlyList<DatasetEntry> WriteClassified(DatasetExport dataset, BatchItem item, string split, string stem,
        ItemCorrection? correction, Mat image, IReadOnlyList<Mat?> labels, int jpegQuality)
    {
        if (correction is { Excluded: true })
        {
            RemoveEarlierClassified(dataset, stem, "");
            return [];
        }
        using LabelLayers layers = AnnotationCorrections.Apply(labels, correction, image.Size());
        string? imageClass = DatasetNode.ImageClass(Annotations.Extract(layers.Maps, layers.Classes, polygons: false),
            dataset.Classes, dataset.Background);
        if (imageClass is null)
        {
            RemoveEarlierClassified(dataset, stem, ""); // no objects and no background class: not in the data set
            return [];
        }
        string imagePath = dataset.ImagePath(item, imageClass);
        RemoveEarlierClassified(dataset, stem, imagePath);
        Directory.CreateDirectory(Path.GetDirectoryName(imagePath)!);
        ImageFile.Save(image, imagePath, jpegQuality);
        var entries = new List<DatasetEntry> { new(item.Index, 0, split, Path.GetFileName(imagePath), image.Width, image.Height, []) };
        if (split == DatasetExport.Train && dataset.Augment is { } settings)
        {
            for (int copy = 1; copy <= dataset.Copies; copy++)
            {
                (Mat augmented, IReadOnlyList<Mat?> moved) =
                    Augmentation.Apply(image, layers.Maps, settings, CopySeed(dataset.Seed, item.Index, copy));
                try
                {
                    string copyPath = Path.Combine(Path.GetDirectoryName(imagePath)!,
                        DatasetExport.CopyStem(stem, copy) + BatchPlan.ExtensionOf(dataset.ImageFormat));
                    ImageFile.Save(augmented, copyPath, jpegQuality);
                    entries.Add(new DatasetEntry(item.Index, copy, split, Path.GetFileName(copyPath), augmented.Width, augmented.Height, []));
                }
                finally
                {
                    augmented.Dispose();
                    foreach (Mat? map in moved)
                    {
                        map?.Dispose();
                    }
                }
            }
        }
        return entries;
    }

    /// <summary>
    /// Classification: what an earlier run left of this item in ANY class folder of both splits - its class may
    /// have changed (another threshold, a correction) - and its old augmented copies; <paramref name="keep"/> stays.
    /// </summary>
    private static void RemoveEarlierClassified(DatasetExport dataset, string stem, string keep)
    {
        foreach (string split in Splits)
        {
            string splitFolder = Path.Combine(dataset.Folder, split);
            if (!Directory.Exists(splitFolder))
            {
                continue;
            }
            foreach (string classFolder in Directory.EnumerateDirectories(splitFolder))
            {
                foreach (string extension in ImageExtensions)
                {
                    string path = Path.Combine(classFolder, stem + extension);
                    if (!string.Equals(path, keep, StringComparison.OrdinalIgnoreCase))
                    {
                        FileRetry.Run(() => File.Delete(path));
                    }
                }
                foreach (string file in Directory.EnumerateFiles(classFolder, stem + "_aug*"))
                {
                    if (CopyOf(Path.GetFileNameWithoutExtension(file)) is { } original
                        && string.Equals(original, stem, StringComparison.OrdinalIgnoreCase))
                    {
                        FileRetry.Run(() => File.Delete(file));
                    }
                }
            }
        }
    }

    /// <summary>Saves one image of the data set with its annotations (YOLO: its .txt; COCO: kept in the entry).</summary>
    private static DatasetEntry WriteImage(DatasetExport dataset, int index, int copy, string split, string stem, Mat image,
        IReadOnlyList<Mat?> labels, IReadOnlyList<int> classOfMap, int jpegQuality)
    {
        string imagePath = Path.Combine(dataset.Folder, "images", split, stem + BatchPlan.ExtensionOf(dataset.ImageFormat));
        IReadOnlyList<ClassedObject> objects = Annotations.Extract(labels, classOfMap, dataset.Shapes == AnnotationShape.Polygons);
        ImageFile.Save(image, imagePath, jpegQuality);
        if (dataset.Format == DatasetFormat.Yolo)
        {
            string lines = YoloLines(objects, image.Width, image.Height, dataset.Shapes);
            FileRetry.Run(() => File.WriteAllText(LabelPath(dataset, split, stem), lines));
            objects = []; // nothing to keep: the .txt is the annotation
        }
        return new DatasetEntry(index, copy, split, Path.GetFileName(imagePath), image.Width, image.Height, objects);
    }

    /// <summary>
    /// The seed of one augmented copy, from the node's seed, the item and the copy number. Mixed (SplitMix64's
    /// finalizer), not just added: seeds 1 + 2 and 2 + 1 must not give the same copy. Not HashCode.Combine - its
    /// result changes with every start of the program.
    /// </summary>
    internal static int CopySeed(int seed, int index, int copy)
    {
        ulong x = (ulong)(uint)seed * 0x9E3779B97F4A7C15UL ^ (ulong)(uint)index * 0xC2B2AE3D27D4EB4FUL
                  ^ (ulong)(uint)copy * 0x165667B19E3779F9UL;
        x ^= x >> 33;
        x *= 0xFF51AFD7ED558CCDUL;
        x ^= x >> 33;
        return (int)(x & int.MaxValue);
    }

    /// <summary>
    /// What an earlier run left of this item: the image in the other split or in another format, its .txt files,
    /// and its augmented copies ("stem_aug3.jpg" and their .txt) in both splits.
    /// </summary>
    private static void RemoveEarlierFiles(DatasetExport dataset, string stem, string imagePath)
    {
        foreach (string split in Splits)
        {
            foreach (string extension in ImageExtensions)
            {
                string path = Path.Combine(dataset.Folder, "images", split, stem + extension);
                if (!string.Equals(path, imagePath, StringComparison.OrdinalIgnoreCase))
                {
                    FileRetry.Run(() => File.Delete(path)); // no exception when it does not exist; retried while scanned
                }
            }
            // Both splits: the item's own .txt is written again right after (an image without objects too).
            string labels = Path.Combine(dataset.Folder, "labels", split);
            if (Directory.Exists(labels))
            {
                FileRetry.Run(() => File.Delete(LabelPath(dataset, split, stem)));
            }
            foreach (string folder in new[] { Path.Combine(dataset.Folder, "images", split), labels }.Where(Directory.Exists))
            {
                // The file system filters by "stem_aug*", the pattern makes sure it is "stem_aug<number>.<ext>" exactly
                // (an item called "stem_augment" is somebody else).
                foreach (string file in Directory.EnumerateFiles(folder, stem + "_aug*"))
                {
                    if (CopyOf(Path.GetFileNameWithoutExtension(file)) is { } original
                        && string.Equals(original, stem, StringComparison.OrdinalIgnoreCase))
                    {
                        FileRetry.Run(() => File.Delete(file));
                    }
                }
            }
        }
    }

    private static readonly Regex CopyName = new(@"^(?<stem>.+)_aug\d+$", RegexOptions.CultureInvariant);

    /// <summary>"clip_0010_aug2" -> "clip_0010"; null for a name that is not a copy.</summary>
    private static string? CopyOf(string fileStem) =>
        CopyName.Match(fileStem) is { Success: true } match ? match.Groups["stem"].Value : null;

    /// <summary>
    /// YOLO: one line per object, "class x_center y_center width height" (boxes) or "class x1 y1 x2 y2 ..." (polygon),
    /// all relative to the image size (0..1). An image without objects gets an empty file: a background example.
    /// </summary>
    internal static string YoloLines(IReadOnlyList<ClassedObject> objects, int width, int height, AnnotationShape shapes)
    {
        var text = new StringBuilder();
        foreach ((int classIndex, AnnotatedObject o) in objects)
        {
            text.Append(classIndex.ToString(CultureInfo.InvariantCulture)); // the class number = position in the list
            if (shapes == AnnotationShape.Boxes)
            {
                Rect box = o.Box;
                AppendNumber(text, (box.X + box.Width / 2.0) / width);
                AppendNumber(text, (box.Y + box.Height / 2.0) / height);
                AppendNumber(text, (double)box.Width / width);
                AppendNumber(text, (double)box.Height / height);
            }
            else
            {
                // YOLO segmentation has one polygon per object: the largest outline.
                foreach (Point p in o.Polygons[0])
                {
                    AppendNumber(text, (double)p.X / width);
                    AppendNumber(text, (double)p.Y / height);
                }
            }
            text.Append('\n');
        }
        return text.ToString();
    }

    private static void AppendNumber(StringBuilder text, double value) =>
        text.Append(' ').Append(Math.Clamp(value, 0, 1).ToString("0.######", CultureInfo.InvariantCulture));

    /// <summary>The consumer's part: remembers what an item added (one thread only, no lock needed).</summary>
    public void Add(IEnumerable<DatasetEntry> entries) => _entries.AddRange(entries);

    /// <summary>After the run (also a cancelled one): data.yaml for YOLO, the merged JSON files for COCO.</summary>
    public void Finish()
    {
        if (_dataset.Format == DatasetFormat.Classification)
        {
            return; // the folders are the annotation: nothing shared to write
        }
        if (_dataset.Format == DatasetFormat.Yolo)
        {
            File.WriteAllText(Path.Combine(_dataset.Folder, "data.yaml"), DataYaml(_dataset.Classes));
            return;
        }
        // Every item of this run is removed from BOTH files - with all its old copies - before its new entries are
        // added: it may have moved to the other split, or have fewer copies now.
        var replaced = new HashSet<string>(_entries.Where(e => e.Copy == 0).Select(e => Path.GetFileNameWithoutExtension(e.FileName)),
            StringComparer.OrdinalIgnoreCase);
        foreach (string split in Splits)
        {
            List<DatasetEntry> entries = _entries.Where(e => e.Split == split).OrderBy(e => e.Index).ThenBy(e => e.Copy).ToList();
            JsonObject? existing = _existingCoco[split];
            if (entries.Count == 0 && existing is null)
            {
                continue; // nothing to say: no empty file
            }
            File.WriteAllText(CocoPath(_dataset, split), Coco(existing, entries, replaced, _dataset).ToJsonString(Json));
        }
    }

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>
    /// No "path:" on purpose: Ultralytics then uses the folder of data.yaml itself, so the data set can be moved or
    /// copied to another machine (a relative path would be resolved against Ultralytics' own datasets folder).
    /// </summary>
    internal static string DataYaml(IReadOnlyList<string> classes) =>
        "# Created by VisionNodes. Train with e.g.: yolo detect train data=data.yaml model=yolo11n.pt\n" +
        "train: images/train\n" +
        "val: images/val\n" +
        "names:\n" +
        // YAML single quotes: a ' inside is written twice.
        string.Concat(classes.Select((name, i) => $"  {i}: {Quoted(name)}\n"));

    /// <summary>
    /// The data.yaml a training is given: the same, for a data set in another folder (<paramref name="folder"/>, a full path).
    /// </summary>
    internal static string DataYaml(IReadOnlyList<string> classes, string folder) => $"path: {Quoted(folder)}\n" + DataYaml(classes);

    private static string Quoted(string text) => $"'{text.Replace("'", "''", StringComparison.Ordinal)}'";

    /// <summary>
    /// The class names of a data.yaml written by <see cref="DataYaml(IReadOnlyList{string})"/>; null when its "names"
    /// are in another form (a data set from elsewhere). Everything else in the file is ignored.
    /// </summary>
    internal static IReadOnlyList<string>? ReadClasses(string yaml)
    {
        var names = new List<string>();
        foreach (string line in yaml.Split('\n').Select(l => l.TrimEnd()).SkipWhile(l => l != "names:").Skip(1).TakeWhile(l => l.StartsWith(' ')))
        {
            string prefix = $"  {names.Count}: '";
            if (!line.StartsWith(prefix, StringComparison.Ordinal) || line.Length == prefix.Length || line[^1] != '\'')
            {
                return null;
            }
            names.Add(line[prefix.Length..^1].Replace("''", "'", StringComparison.Ordinal));
        }
        return names.Count > 0 ? names : null;
    }

    /// <summary>
    /// A COCO file: the entries of earlier runs that this run did not replace, then this run's items with new ids.
    /// One category per class (id = position + 1: COCO ids start at 1). Boxes are [x, y, width, height] in pixels;
    /// "area" is the object's pixel count.
    /// </summary>
    private static JsonObject Coco(JsonObject? existing, IReadOnlyList<DatasetEntry> entries, HashSet<string> replaced,
        DatasetExport dataset)
    {
        var images = new JsonArray();
        var annotations = new JsonArray();
        var keptImageIds = new HashSet<long>();
        long nextImageId = 1, nextAnnotationId = 1;

        if (existing is not null)
        {
            foreach (JsonNode? image in existing["images"]?.AsArray() ?? [])
            {
                string? file = image?["file_name"]?.GetValue<string>();
                long id = image?["id"]?.GetValue<long>() ?? 0;
                nextImageId = Math.Max(nextImageId, id + 1);
                string? stem = file is null ? null : Path.GetFileNameWithoutExtension(file);
                if (stem is not null && !replaced.Contains(stem) && !(CopyOf(stem) is { } original && replaced.Contains(original)))
                {
                    images.Add(image!.DeepClone());
                    keptImageIds.Add(id);
                }
            }
            foreach (JsonNode? annotation in existing["annotations"]?.AsArray() ?? [])
            {
                nextAnnotationId = Math.Max(nextAnnotationId, (annotation?["id"]?.GetValue<long>() ?? 0) + 1);
                if (annotation?["image_id"]?.GetValue<long>() is { } imageId && keptImageIds.Contains(imageId))
                {
                    annotations.Add(annotation.DeepClone());
                }
            }
        }

        foreach (DatasetEntry entry in entries)
        {
            long imageId = nextImageId++;
            images.Add(new JsonObject
            {
                ["id"] = imageId,
                ["file_name"] = entry.FileName,
                ["width"] = entry.Width,
                ["height"] = entry.Height
            });
            foreach ((int classIndex, AnnotatedObject o) in entry.Objects)
            {
                var annotation = new JsonObject
                {
                    ["id"] = nextAnnotationId++,
                    ["image_id"] = imageId,
                    ["category_id"] = classIndex + 1,
                    ["bbox"] = new JsonArray(o.Box.X, o.Box.Y, o.Box.Width, o.Box.Height),
                    ["area"] = o.Area,
                    ["iscrowd"] = 0
                };
                // Only with polygons: an EMPTY "segmentation" makes some tools (Detectron2) drop the object.
                if (dataset.Shapes == AnnotationShape.Polygons)
                {
                    annotation["segmentation"] = new JsonArray(o.Polygons
                        .Select(polygon => (JsonNode)new JsonArray(polygon.SelectMany(p => new JsonNode[] { p.X, p.Y }).ToArray()))
                        .ToArray());
                }
                annotations.Add(annotation);
            }
        }

        return new JsonObject
        {
            ["info"] = new JsonObject { ["description"] = "Created by VisionNodes" },
            ["images"] = images,
            ["annotations"] = annotations,
            ["categories"] = new JsonArray(dataset.Classes
                .Select((name, i) => (JsonNode)new JsonObject { ["id"] = i + 1, ["name"] = name, ["supercategory"] = "none" })
                .ToArray())
        };
    }
}
