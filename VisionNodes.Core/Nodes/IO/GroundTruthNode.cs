using System.Reflection;
using OpenCvSharp;
using VisionNodes.Core.Algorithms;
using VisionNodes.Core.Batch;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Groups;
using VisionNodes.Core.IO;
using VisionNodes.Core.Model;

namespace VisionNodes.Core.Nodes.IO;

/// <summary>
/// The image a graph is working on right now - for a node that reads its OWN file to match it (the ground truth of
/// that image). A value: two equal items are the same image, so setting the same item again recomputes nothing.
/// </summary>
/// <remarks>
/// In the editor an Image folder's preview is kept as folder + filter + number, not as a path: finding the path lists
/// the folder, and that happens in the evaluation (off the UI thread), not every time a slider moves.
/// </remarks>
public sealed record SourceItem
{
    /// <summary>The image or video file; null for an Image folder's preview (see <see cref="Folder"/>).</summary>
    public string? File { get; init; }

    public string? Folder { get; init; }

    public string Filter { get; init; } = "";

    /// <summary>The Image folder's preview number (1 = first).</summary>
    public int Index { get; init; }

    /// <summary>The frame of a video; null for an image.</summary>
    public int? Frame { get; init; }

    /// <summary>The item of a batch run (or of a sweep).</summary>
    public static SourceItem Of(BatchItem item) => new() { File = item.SourcePath, Frame = item.Frame };

    /// <exception cref="InvalidOperationException">An Image folder without that image.</exception>
    /// <exception cref="DirectoryNotFoundException">The Image folder does not exist.</exception>
    public string ResolveFile() => File ?? ImageFolderNode.PreviewFile(Folder, Filter, Index);

    /// <summary>
    /// What the editor shows: the preview of the graph's one source - an Image folder or a Video, otherwise a single
    /// Load image. Null when there is none, or several (then "the" image is not defined).
    /// </summary>
    internal static SourceItem? PreviewOf(GraphSnapshot snapshot)
    {
        List<Node> sources = snapshot.Nodes.Where(n => n is ImageFolderNode or VideoNode && !n.IsBypassed).ToList();
        if (sources.Count == 1)
        {
            return sources[0] switch
            {
                ImageFolderNode folder => new SourceItem { Folder = folder.Folder, Filter = folder.Filter, Index = folder.PreviewIndex },
                VideoNode video => new SourceItem { File = video.FilePath, Frame = video.PreviewFrame },
                _ => null
            };
        }
        if (sources.Count > 1)
        {
            return null;
        }
        List<LoadImageNode> images = snapshot.Nodes.OfType<LoadImageNode>().Where(n => !n.IsBypassed).ToList();
        return images.Count == 1 && !string.IsNullOrWhiteSpace(images[0].FilePath) ? new SourceItem { File = images[0].FilePath } : null;
    }

    /// <summary>
    /// Why <see cref="PreviewOf"/> found no image: no source, a Load image without a file, or several sources - the
    /// last one usually a copied Image folder, so the message says how to wire two pipelines from one source.
    /// </summary>
    internal static string WhyNone(GraphSnapshot snapshot)
    {
        List<Node> sources = snapshot.Nodes.Where(n => n is ImageFolderNode or VideoNode && !n.IsBypassed).ToList();
        if (sources.Count == 0)
        {
            sources = snapshot.Nodes.Where(n => n is LoadImageNode && !n.IsBypassed).ToList();
        }
        return sources.Count switch
        {
            0 => "Which image? The graph has no source - add an Image folder, a Video or a Load image: the ground truth " +
                 "file is found by the name of its image.",
            1 => "Which image? The Load image has no file yet.",
            _ => $"Which image? The graph has {sources.Count} sources ({Names(sources)}), so the ground truth cannot tell " +
                 "whose image it belongs to. Keep ONE and wire every pipeline from it - an output can feed any number " +
                 "of inputs. (Or bypass the others.)"
        };

        // "2 x Image folder, Video" - by the names of the node types, as in the palette.
        static string Names(List<Node> nodes) => string.Join(", ", nodes
            .GroupBy(n => n.GetType().GetCustomAttribute<NodeAttribute>()?.DisplayName ?? n.GetType().Name)
            .Select(g => g.Count() > 1 ? $"{g.Count()} x {g.Key}" : g.Key));
    }
}

/// <summary>
/// The true objects of the image being processed, read from a folder of ground truth files named like the images -
/// what <see cref="Nodes.Analysis.EvaluateSegmentationNode"/> compares the pipeline's result with.
/// </summary>
/// <remarks>
/// <para>
/// The node does not know the image by itself (it has no input for it): whoever evaluates the graph tells it -
/// the editor its preview, a batch run or a sweep their item (<see cref="Item"/>). Like the Image folder's BatchFile,
/// it is set on a COPY of the node in a snapshot, so the parallel workers never share a value.
/// </para>
/// </remarks>
[Node("io.ground-truth", "Ground truth", Category = "Input/Output",
    Description = "The true objects of the current image, from a folder of files named like the images - to measure the pipeline.")]
public sealed class GroundTruthNode : Node, IFileSource
{
    public const string LabelsPort = "labels";
    public const string MaskPort = "mask";

    public GroundTruthNode()
    {
        AddOutput(LabelsPort, "Objects", PortType.Labels);
        AddOutput(MaskPort, "Mask", PortType.BinaryMask);
    }

    [Param("Folder", Kind = ParamKind.FolderPath, Description = "The folder of the ground truth files.")]
    public string? Folder
    {
        get => _folder;
        set => SetParameter(ref _folder, value);
    }
    private string? _folder;

    [Param("File name",
        Description = "The file of the current image: {name} = its name without extension, {ext} = its extension, " +
                      "{frame} = the frame of a video. * and ? match anything, e.g. {name}.* (any image type) or {name}_mask.png.")]
    public string FileName
    {
        get => _fileName;
        set => SetParameter(ref _fileName, value);
    }
    private string _fileName = "{name}.*";

    [Param("Objects")]
    public GroundTruthObjects Objects
    {
        get => _objects;
        set => SetParameter(ref _objects, value);
    }
    private GroundTruthObjects _objects = GroundTruthObjects.Regions;

    /// <summary>
    /// The image the graph works on; null when nobody said (no single source). Not a [Param]: never saved or shown.
    /// Through SetParameter: another image = a new Version, so the node and what depends on it are recomputed.
    /// </summary>
    internal SourceItem? Item
    {
        get => _item;
        set => SetParameter(ref _item, value);
    }
    private SourceItem? _item;

    /// <summary>
    /// Why there is no <see cref="Item"/> (no source, several...), set together with it; the node's error message.
    /// Through SetParameter too: when the reason changes (a second source added), the message follows.
    /// </summary>
    internal string? NoItemReason
    {
        get => _noItemReason;
        set => SetParameter(ref _noItemReason, value);
    }
    private string? _noItemReason;

    /// <summary>
    /// The editor: every Ground truth node of the live graph (groups included) follows the preview of the graph's
    /// source. Called on the UI thread right before a snapshot is taken; changes a node only when its image changed.
    /// </summary>
    internal static void FollowPreview(Graph root)
    {
        List<GroundTruthNode> nodes = GraphWalk.AllNodes(root).OfType<GroundTruthNode>().ToList();
        if (nodes.Count == 0)
        {
            return;
        }
        GraphSnapshot snapshot = root.CreateSnapshot();
        SourceItem? item = SourceItem.PreviewOf(snapshot);
        string? reason = item is null ? SourceItem.WhyNone(snapshot) : null;
        foreach (GroundTruthNode node in nodes)
        {
            node.Item = item;
            node.NoItemReason = reason;
        }
    }

    /// <summary>A batch run or a sweep: the Ground truth nodes of <paramref name="snapshot"/> (copies) get <paramref name="item"/>.</summary>
    internal static GraphSnapshot Bind(GraphSnapshot snapshot, SourceItem item)
    {
        foreach (Guid id in snapshot.Nodes.OfType<GroundTruthNode>().Select(n => n.Id).ToList())
        {
            snapshot = snapshot.WithChangedNode<GroundTruthNode>(id, node => node.Item = item);
        }
        return snapshot;
    }

    /// <summary>The ground truth file of <paramref name="item"/>.</summary>
    /// <exception cref="InvalidOperationException">No folder, or no matching file (the message says what was looked for).</exception>
    public string FindFile(SourceItem item)
    {
        string? folder = Folder;
        if (string.IsNullOrWhiteSpace(folder))
        {
            throw new InvalidOperationException("No folder selected.");
        }
        if (!Directory.Exists(folder))
        {
            throw new InvalidOperationException($"Folder '{folder}' does not exist.");
        }
        string source = item.ResolveFile();
        string name = FormatName(FileName, source, item.Frame);
        if (name.IndexOfAny(['*', '?']) < 0)
        {
            string path = Path.Combine(folder, name);
            return File.Exists(path)
                ? path
                : throw new InvalidOperationException($"No ground truth for '{Path.GetFileName(source)}': '{name}' is not in '{folder}'.");
        }
        // A pattern: the first matching IMAGE by name ("{name}.*" must not pick a.json next to a.png).
        return Directory.EnumerateFiles(folder, name).Where(ImageFile.HasImageExtension).Order(StringComparer.OrdinalIgnoreCase)
                   .FirstOrDefault()
               ?? throw new InvalidOperationException($"No ground truth for '{Path.GetFileName(source)}': no image matches '{name}' in '{folder}'.");
    }

    /// <summary>"{name}_mask.png" for "C:\in\cell.tif" -> "cell_mask.png"; {frame} is the number without padding.</summary>
    public static string FormatName(string pattern, string sourcePath, int? frame) => pattern
        .Replace("{name}", Path.GetFileNameWithoutExtension(sourcePath), StringComparison.Ordinal)
        .Replace("{ext}", Path.GetExtension(sourcePath).TrimStart('.'), StringComparison.Ordinal)
        .Replace("{frame}", frame?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "", StringComparison.Ordinal);

    public string? GetFileStamp() => Item is { } item ? FileStamp.Of(FindFile(item)) : null;

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        SourceItem item = Item ?? throw new InvalidOperationException(NoItemReason ??
            "Which image? The graph needs exactly one source - an Image folder, a Video or a single Load image - " +
            "whose files the ground truth is named after.");
        string path = FindFile(item);
        // As stored: 16-bit label maps and colourings keep their values (ImageFile.Load would make 8-bit pictures).
        using Mat raw = Cv2.ImDecode(FileRetry.Run(() => File.ReadAllBytes(path)), ImreadModes.Unchanged);
        if (raw.Empty())
        {
            throw new InvalidOperationException($"'{Path.GetFileName(path)}' is not a readable image.");
        }
        Mat labels = GroundTruthLabels.FromImage(raw, Objects);
        outputs.SetImage(LabelsPort, labels);
        var mask = new Mat();
        Cv2.Compare(labels, 0, mask, CmpTypes.GT);
        outputs.SetImage(MaskPort, mask);
    }
}
