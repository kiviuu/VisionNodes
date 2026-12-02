using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenCvSharp;
using VisionNodes.Core.Algorithms;
using VisionNodes.Core.IO;
using VisionNodes.Core.Nodes.IO;

namespace VisionNodes.Core.Batch;

/// <summary>What one item added to the data set (kept for COCO, whose files are written at the end).</summary>
/// <param name="Objects">The annotations; empty for YOLO (already in the item's .txt file).</param>
internal sealed record DatasetEntry(int Index, string Split, string FileName, int Width, int Height,
    IReadOnlyList<AnnotatedObject> Objects);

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
    /// One item, on a worker thread: saves the image into its split, writes its YOLO .txt and removes files of the
    /// same name that an earlier run left in the other split.
    /// </summary>
    /// <param name="image">Borrowed from the evaluation cache: only read.</param>
    /// <param name="labels">Borrowed from the evaluation cache: only read.</param>
    public static DatasetEntry WriteItem(DatasetExport dataset, BatchItem item, Mat image, Mat labels, int jpegQuality)
    {
        string split = dataset.SplitOf(item);
        string stem = DatasetExport.StemOf(item);
        string imagePath = dataset.ImagePath(item);
        IReadOnlyList<AnnotatedObject> objects = Annotations.Extract(labels, dataset.Shapes == AnnotationShape.Polygons);

        RemoveOtherCopies(dataset, stem, imagePath);
        ImageFile.Save(image, imagePath, jpegQuality);
        if (dataset.Format == DatasetFormat.Yolo)
        {
            File.WriteAllText(LabelPath(dataset, split, stem), YoloLines(objects, image.Width, image.Height, dataset.Shapes));
            objects = []; // nothing to keep: the .txt is the annotation
        }
        return new DatasetEntry(item.Index, split, Path.GetFileName(imagePath), image.Width, image.Height, objects);
    }

    /// <summary>The same item from an earlier run: in the other split, or saved in another image format.</summary>
    private static void RemoveOtherCopies(DatasetExport dataset, string stem, string imagePath)
    {
        foreach (string split in Splits)
        {
            foreach (string extension in ImageExtensions)
            {
                string path = Path.Combine(dataset.Folder, "images", split, stem + extension);
                if (!string.Equals(path, imagePath, StringComparison.OrdinalIgnoreCase))
                {
                    File.Delete(path); // no exception when it does not exist
                }
            }
            // Both splits: the item's own .txt is written again right after (an image without objects too).
            string label = LabelPath(dataset, split, stem);
            if (Directory.Exists(Path.GetDirectoryName(label)))
            {
                File.Delete(label);
            }
        }
    }

    /// <summary>
    /// YOLO: one line per object, "class x_center y_center width height" (boxes) or "class x1 y1 x2 y2 ..." (polygon),
    /// all relative to the image size (0..1). An image without objects gets an empty file: a background example.
    /// </summary>
    internal static string YoloLines(IReadOnlyList<AnnotatedObject> objects, int width, int height, AnnotationShape shapes)
    {
        var text = new StringBuilder();
        foreach (AnnotatedObject o in objects)
        {
            text.Append('0'); // the class index: one class per data set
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
    public void Add(DatasetEntry entry) => _entries.Add(entry);

    /// <summary>After the run (also a cancelled one): data.yaml for YOLO, the merged JSON files for COCO.</summary>
    public void Finish()
    {
        if (_dataset.Format == DatasetFormat.Yolo)
        {
            File.WriteAllText(Path.Combine(_dataset.Folder, "data.yaml"), DataYaml(_dataset.ClassName));
            return;
        }
        // Every item of this run is removed from BOTH files before its new entry is added: it may have moved to
        // the other split since an earlier run.
        var replaced = new HashSet<string>(_entries.Select(e => Path.GetFileNameWithoutExtension(e.FileName)),
            StringComparer.OrdinalIgnoreCase);
        foreach (string split in Splits)
        {
            List<DatasetEntry> entries = _entries.Where(e => e.Split == split).OrderBy(e => e.Index).ToList();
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
    internal static string DataYaml(string className) =>
        "# Created by VisionNodes. Train with e.g.: yolo detect train data=data.yaml model=yolo11n.pt\n" +
        "train: images/train\n" +
        "val: images/val\n" +
        "names:\n" +
        $"  0: '{className.Replace("'", "''", StringComparison.Ordinal)}'\n"; // YAML single quotes: ' is written twice

    /// <summary>
    /// A COCO file: the entries of earlier runs that this run did not replace, then this run's items with new ids.
    /// One category (id 1). Boxes are [x, y, width, height] in pixels; "area" is the object's pixel count.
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
                if (file is not null && !replaced.Contains(Path.GetFileNameWithoutExtension(file)))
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
            foreach (AnnotatedObject o in entry.Objects)
            {
                var annotation = new JsonObject
                {
                    ["id"] = nextAnnotationId++,
                    ["image_id"] = imageId,
                    ["category_id"] = 1,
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
            ["categories"] = new JsonArray(new JsonObject { ["id"] = 1, ["name"] = dataset.ClassName, ["supercategory"] = "none" })
        };
    }
}
