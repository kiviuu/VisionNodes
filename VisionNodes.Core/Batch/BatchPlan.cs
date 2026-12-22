using System.Reflection;
using VisionNodes.Core.Algorithms;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.IO;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.IO;
using VisionNodes.Core.Nodes.Scripting;

namespace VisionNodes.Core.Batch;

/// <summary>One image of a batch run: where it comes from and where its result goes.</summary>
/// <param name="Index">0-based position in the run (= row of the CSV).</param>
public sealed record BatchItem(int Index, string SourcePath, string OutputPath)
{
    /// <summary>For a video source: the frame this item processes; null for an image file.</summary>
    public int? Frame { get; init; }

    /// <summary>How the item is called in progress, errors and CSV files: "a.png" or "clip.mp4 #120".</summary>
    public string Label => Frame is { } frame ? $"{Path.GetFileName(SourcePath)} #{frame}" : Path.GetFileName(SourcePath);
}

/// <summary>One CSV column: a Number output of some node, e.g. "Measure objects / Objects".</summary>
public sealed record MeasurementColumn(OutputRef Output, string Header);

/// <summary>A Table output written to its own CSV file (objects.csv): one row per object of every image.</summary>
public sealed record TableExport(OutputRef Output, string FilePath, IReadOnlyList<string> Columns);

/// <summary>
/// The run writes the Output node's images as ONE video, in the order of the items, instead of a file per image.
/// </summary>
/// <param name="FramesPerSecond">How fast the video plays (see <see cref="OutputNode.FrameRate"/>).</param>
public sealed record VideoExport(string FilePath, VideoFormat Format, double FramesPerSecond);

/// <summary>
/// The training data set a run writes (a <see cref="DatasetNode"/> in the graph): where its inputs come from, the
/// settings, and the split of every item - decided before the run, so it does not depend on the workers' order.
/// </summary>
/// <param name="Objects">Per class: where its label map comes from; null = that class input is not connected.</param>
/// <param name="Classes">The class names; the index is the class number in the files.</param>
/// <param name="IsValidation">Per item (by <see cref="BatchItem.Index"/>): true = val, false = train.</param>
public sealed record DatasetExport(Guid NodeId, OutputRef Image, IReadOnlyList<OutputRef?> Objects, string Folder,
    DatasetFormat Format, AnnotationShape Shapes, IReadOnlyList<string> Classes, OutputFormat ImageFormat,
    IReadOnlyList<bool> IsValidation)
{
    public const string Train = "train";
    public const string Val = "val";

    public string SplitOf(BatchItem item) => IsValidation[item.Index] ? Val : Train;

    public int ValidationCount => IsValidation.Count(v => v);

    /// <summary>Augmented copies of every TRAINING item (0 = none); never of validation items.</summary>
    public int Copies { get; init; }

    /// <summary>How the copies differ; null when <see cref="Copies"/> is 0.</summary>
    public AugmentSettings? Augment { get; init; }

    /// <summary>The node's seed: the split and every augmented copy are drawn from it.</summary>
    public int Seed { get; init; }

    /// <summary>Classification: the class of images without objects; null = they are left out.</summary>
    public string? Background { get; init; }

    /// <summary>Classification: every folder an image can go to (the classes and the background).</summary>
    public IReadOnlyList<string> ClassFolders => Background is { } background ? [.. Classes, background] : Classes;

    /// <summary>The user's corrections of the annotations (review window), by item file name.</summary>
    public AnnotationCorrections Corrections { get; init; } = AnnotationCorrections.None;

    /// <summary>How many augmented images the run adds (copies of the training items).</summary>
    public int AugmentedCount => Copies * (IsValidation.Count - ValidationCount);

    /// <summary>File name (no extension) of copy <paramref name="copy"/> (1, 2...) of an item: "clip_0010_aug2".</summary>
    public static string CopyStem(string stem, int copy) => $"{stem}_aug{copy}";

    /// <summary>The file name of an item in the data set (no extension): the same name the Output node gives it.</summary>
    public static string StemOf(BatchItem item) => Path.GetFileNameWithoutExtension(item.OutputPath);

    /// <summary>
    /// Is <paramref name="folder"/> (a full path) one of the folders whose images a run may overwrite or delete:
    /// images/train and images/val, or for classification any class folder in train and val - also one that is not
    /// among this run's classes.
    /// </summary>
    public bool ReplacesFilesIn(string folder)
    {
        string? splitFolder = Format == DatasetFormat.Classification ? Path.GetDirectoryName(folder) : folder;
        string root = Format == DatasetFormat.Classification ? Folder : Path.Combine(Folder, "images");
        return new[] { Train, Val }.Any(split => string.Equals(splitFolder, Path.Combine(root, split), StringComparison.OrdinalIgnoreCase));
    }

    /// <param name="imageClass">Classification: the folder (class) the image goes to.</param>
    public string ImagePath(BatchItem item, string? imageClass = null) => Format == DatasetFormat.Classification
        ? Path.Combine(Folder, SplitOf(item), imageClass ?? throw new ArgumentNullException(nameof(imageClass)),
            StemOf(item) + BatchPlan.ExtensionOf(ImageFormat))
        : Path.Combine(Folder, "images", SplitOf(item), StemOf(item) + BatchPlan.ExtensionOf(ImageFormat));
}

/// <summary>
/// Everything a batch run needs, worked out and CHECKED before the first image is touched:
/// the source node, the list of files, the output path of every file, the CSV columns.
/// </summary>
/// <remarks>
/// <para>
/// Two phases - plan, then run - so that configuration mistakes (no output folder, two files that would
/// be saved under the same name, a result that would overwrite its own source...) are reported
/// immediately, and the batch window can show "24 images -> C:\results" before anything starts.
/// </para>
/// <para>
/// Built from a <see cref="GraphSnapshot"/>: the run is independent of later edits in the editor.
/// </para>
/// </remarks>
public sealed class BatchPlan
{
    public const string CsvFileName = "measurements.csv";

    private BatchPlan(GraphSnapshot snapshot, Guid sourceNodeId, OutputRef? result, string sourceFolder,
        string outputFolder, ResultFormat format, IReadOnlyList<BatchItem> items, string? csvPath,
        IReadOnlyList<MeasurementColumn> columns, IReadOnlyList<TableExport> tables)
    {
        Tables = tables;
        Snapshot = snapshot;
        SourceNodeId = sourceNodeId;
        Result = result;
        SourceFolder = sourceFolder;
        OutputFolder = outputFolder;
        Format = format;
        Items = items;
        CsvPath = csvPath;
        Columns = columns;
    }

    public GraphSnapshot Snapshot { get; }

    /// <summary>The <see cref="ImageFolderNode"/> whose file changes from item to item.</summary>
    public Guid SourceNodeId { get; }

    /// <summary>
    /// The output wired into the Output node: the image that is saved. Null when the run saves no result images (the
    /// Output node has no folder and the run writes a data set instead).
    /// </summary>
    public OutputRef? Result { get; }

    /// <summary>The run saves the Output node's image of every item (see <see cref="Result"/>).</summary>
    public bool SavesResults => Result is not null;

    public string SourceFolder { get; }

    /// <summary>Where the results and the CSV files go: the Output node's folder, or the data set's when it has none.</summary>
    public string OutputFolder { get; }

    public ResultFormat Format { get; }

    public IReadOnlyList<BatchItem> Items { get; }

    /// <summary>Full path of measurements.csv, or null when the Output node does not ask for it.</summary>
    public string? CsvPath { get; }

    public IReadOnlyList<MeasurementColumn> Columns { get; }

    /// <summary>Per-object tables, each into its own CSV (empty when the Output node does not ask for CSV).</summary>
    public IReadOnlyList<TableExport> Tables { get; }

    /// <summary>The source is a Video node: the items are its frames, read in order by one reader.</summary>
    public bool IsVideo { get; private init; }

    /// <summary>The training data set the run writes; null when the graph has no (active) Dataset node.</summary>
    public DatasetExport? Dataset { get; private init; }

    /// <summary>
    /// The results go into one video (a video format on the Output node); null when every result is its own image
    /// file - or when no results are saved at all.
    /// </summary>
    public VideoExport? Video { get; private init; }

    /// <summary>
    /// What will go wrong on every item but does not stop the run - e.g. a YOLO node without its model: it fails on
    /// each picture, the rest of the graph (a Dataset node, other results) still works. Said once, before the run.
    /// </summary>
    public IReadOnlyList<string> Warnings { get; private init; } = [];

    /// <summary>The default frame rate of a video made from an image folder (no source rate to follow).</summary>
    public const double ImageFolderFrameRate = 10;

    /// <summary>
    /// Checks the graph and prepares the run. A configuration problem is a USER error, so it is returned
    /// as a message (null plan), not thrown - the same rule as Graph.Connect / ConnectResult.
    /// </summary>
    public static BatchPlan? TryCreate(GraphSnapshot snapshot, out string? error)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        error = Check(snapshot, out BatchPlan? plan);
        return plan;
    }

    private static string? Check(GraphSnapshot snapshot, out BatchPlan? plan)
    {
        plan = null;

        string? sourceProblem = PlanSource(snapshot, out Node source, out List<(string Path, int? Frame)> sourceItems,
            out string sourceFolder);
        if (sourceProblem is not null)
        {
            return sourceProblem;
        }

        List<OutputNode> outputNodes = snapshot.Nodes.OfType<OutputNode>().ToList();
        if (outputNodes.Count != 1)
        {
            return $"A batch run needs exactly one Output node (found {outputNodes.Count}).";
        }
        OutputNode output = outputNodes[0];

        // Without a folder the Output node saves nothing - allowed when the run writes a data set instead (then the
        // data set is the result, and a second copy of every image would only fill the disk).
        DatasetNode? datasetNode = snapshot.Nodes.OfType<DatasetNode>().FirstOrDefault(n => !n.IsBypassed);
        Connection? feeding = null;
        if (string.IsNullOrWhiteSpace(output.Folder))
        {
            if (datasetNode is null)
            {
                return "Select the Output node and set 'Batch: folder' - where the results are saved. " +
                       "(Or add a Dataset node: then the run can write only a training data set.)";
            }
            if (string.IsNullOrWhiteSpace(datasetNode.Folder))
            {
                return "Select the Dataset node and set its 'Folder' - where the data set is written.";
            }
        }
        else if ((feeding = snapshot.GetInputConnection(output.Id, OutputNode.InputPort)) is null)
        {
            return "Connect something to the Output node: that image is what a batch run saves. " +
                   "(Or clear its 'Batch: folder' when the run should only write a data set.)";
        }
        bool savesResults = feeding is not null;

        // No result images: the names are still planned (the data set uses them, so they must be unique), in the
        // data set's folder - where measurements.csv goes then.
        string outputFolder = Path.GetFullPath(savesResults ? output.Folder! : datasetNode!.Folder!);
        VideoExport? videoExport = null;
        if (savesResults && ResultFormats.ToVideoFormat(output.Format) is { } videoFormat)
        {
            string? videoProblem = PlanVideo(source, output, videoFormat, outputFolder, out videoExport);
            if (videoProblem is not null)
            {
                return videoProblem;
            }
        }
        // A video result: the items' own paths are names only (nothing is written there), like without results.
        string? problem = PlanItems(sourceItems, output, outputFolder, savesResults && videoExport is null, out List<BatchItem> items);
        if (problem is not null)
        {
            return problem;
        }

        problem = PlanDataset(snapshot, items, out DatasetExport? dataset);
        if (problem is not null)
        {
            return problem;
        }

        plan = new BatchPlan(snapshot, source.Id, feeding is null ? null : new OutputRef(feeding.SourceNodeId, feeding.SourcePortId),
            sourceFolder, outputFolder, output.Format, items,
            output.WriteCsv ? Path.Combine(outputFolder, CsvFileName) : null, MeasurementColumns(snapshot),
            output.WriteCsv ? TableExports(snapshot, outputFolder) : [])
        {
            IsVideo = source is VideoNode,
            Dataset = dataset,
            Video = videoExport,
            Warnings = ModelWarnings(snapshot)
        };
        return null;
    }

    /// <summary>
    /// Active nodes whose model file is not chosen or not there (e.g. the fire example before its first training:
    /// the run writes the data set, the YOLO nodes have nothing to run yet).
    /// </summary>
    internal static IReadOnlyList<string> ModelWarnings(GraphSnapshot snapshot)
    {
        var warnings = new List<string>();
        foreach (Node node in snapshot.Nodes.Where(n => n is IModelFileNode && !n.IsBypassed))
        {
            string? path = ((IModelFileNode)node).ModelPath;
            string? problem = string.IsNullOrWhiteSpace(path) ? "has no model"
                : !File.Exists(path) ? $"cannot find its model {Path.GetFileName(path)}"
                : null;
            if (problem is not null)
            {
                warnings.Add($"{DisplayNameOf(node)} {problem}: it fails on every image and its outputs stay empty " +
                             "(the rest of the graph runs). Choose a model or bypass the node (M).");
            }
        }
        return warnings;
    }

    /// <summary>
    /// The one video file of a video result: named by the Output node's pattern ({name} = the source video's or the
    /// folder's name), at the Output node's frame rate - or, at 0, the source's real speed.
    /// </summary>
    private static string? PlanVideo(Node source, OutputNode output, VideoFormat format, string outputFolder, out VideoExport? video)
    {
        video = null;
        if (string.IsNullOrWhiteSpace(output.FileName))
        {
            return "Output node: 'Batch: file name' is empty.";
        }
        string sourcePath = source is VideoNode videoNode
            ? Path.GetFullPath(videoNode.FilePath ?? "")
            : Path.GetFullPath(((ImageFolderNode)source).Folder!).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string name = FormatVideoName(output.FileName, sourcePath);
        if (name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            return $"Output node: '{name}' is not a usable file name for the video.";
        }
        string path = Path.Combine(outputFolder, name + VideoFormats.Extension(format));
        if (string.Equals(path, sourcePath, StringComparison.OrdinalIgnoreCase))
        {
            return $"Saving the video as '{path}' would overwrite the source video. Use another folder or a different file name.";
        }

        double fps = output.FrameRate;
        if (fps <= 0)
        {
            if (source is VideoNode v)
            {
                // The film should play at the real speed: every n-th frame kept means n times fewer frames per second.
                double sourceFps = v.ReadFrameRate();
                fps = (sourceFps > 0 ? sourceFps : 25) / v.Step;
            }
            else
            {
                fps = ImageFolderFrameRate;
            }
        }
        video = new VideoExport(path, format, fps);
        return null;
    }

    /// <summary>
    /// The video's file name (no extension): {name} = the source video's name or the folder's, {ext} = the video's
    /// extension; {index} and {frame} mean nothing for one file and are dropped.
    /// </summary>
    public static string FormatVideoName(string pattern, string sourcePath)
    {
        bool isFile = File.Exists(sourcePath);
        string stem = isFile ? Path.GetFileNameWithoutExtension(sourcePath) : Path.GetFileName(sourcePath);
        return pattern
            .Replace("{name}", stem, StringComparison.Ordinal)
            .Replace("{ext}", isFile ? Path.GetExtension(sourcePath).TrimStart('.') : "", StringComparison.Ordinal)
            .Replace("{index}", "", StringComparison.Ordinal)
            .Replace("{frame}", "", StringComparison.Ordinal)
            .Trim();
    }

    /// <summary>
    /// The source of a run (a batch or a sweep): exactly one Image folder or Video, no live camera, only approved Python
    /// code - and what it gives, one (path, frame) per item.
    /// </summary>
    internal static string? PlanSource(GraphSnapshot snapshot, out Node source, out List<(string Path, int? Frame)> sourceItems,
        out string sourceFolder)
    {
        source = null!;
        sourceItems = [];
        sourceFolder = "";
        // The source: an image folder OR a video - exactly one of them.
        List<Node> sources = snapshot.Nodes.Where(n => n is ImageFolderNode or VideoNode).ToList();
        if (sources.Count != 1)
        {
            return sources.Count == 0
                ? "Add an 'Image folder' node (or a 'Video' node): a batch run processes every image of its folder (or frames of the video)."
                : $"The graph has {sources.Count} 'Image folder' / 'Video' nodes; a batch run needs exactly one.";
        }
        source = sources[0];
        // A camera has no list of images to go through, and every worker would just get "the current picture".
        if (snapshot.Nodes.Any(n => n is CameraNode && !n.IsBypassed))
        {
            return "A batch run cannot read a Camera node. Record a video and use a Video node, or bypass the Camera node.";
        }
        // Python code runs on every item: only approved code, and only with Python set up - checked once, before
        // anything starts, instead of the same error for every image.
        List<PythonNode> python = snapshot.Nodes.OfType<PythonNode>().Where(n => !n.IsBypassed).ToList();
        if (python.Count > 0)
        {
            if (PythonNode.Runtime?.NotReadyReason is { } notReady)
            {
                return notReady;
            }
            if (PythonNode.Runtime is null)
            {
                return "Python nodes cannot run here (no Python set up).";
            }
            int unapproved = python.Count(n => !PythonNode.IsApproved(n.Code, PythonNode.Runtime));
            if (unapproved > 0)
            {
                return $"{unapproved} Python node{(unapproved == 1 ? " has" : "s have")} code that is not approved. Select " +
                       $"{(unapproved == 1 ? "it" : "them")}, read the code and approve it in the parameters - or bypass {(unapproved == 1 ? "it" : "them")}.";
            }
        }

        // What to process: the folder's files, or the video's frames - one (path, frame) per item.
        try
        {
            if (source is VideoNode video)
            {
                string path = Path.GetFullPath(video.FilePath ?? "");
                sourceItems = video.PlanFrames().Select(frame => (path, (int?)frame)).ToList();
                sourceFolder = Path.GetDirectoryName(path)!;
            }
            else
            {
                var folder = (ImageFolderNode)source;
                sourceItems = folder.GetFiles().Select(file => (file, (int?)null)).ToList();
                if (sourceItems.Count == 0)
                {
                    return $"Image folder: no matching images in '{folder.Folder}'.";
                }
                sourceFolder = Path.GetFullPath(folder.Folder!);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return $"{(source is VideoNode ? "Video" : "Image folder")}: {ex.Message}";
        }

        return null;
    }

    /// <summary>The Dataset node's settings, checked, with the split of every item; none when there is no active node.</summary>
    private static string? PlanDataset(GraphSnapshot snapshot, IReadOnlyList<BatchItem> items, out DatasetExport? dataset)
    {
        dataset = null;
        // A bypassed Dataset node is switched off: the run then only writes the Output node's results.
        List<DatasetNode> nodes = snapshot.Nodes.OfType<DatasetNode>().Where(n => !n.IsBypassed).ToList();
        if (nodes.Count == 0)
        {
            return null;
        }
        if (nodes.Count > 1)
        {
            return $"The graph has {nodes.Count} Dataset nodes; a batch run writes one data set (bypass the others).";
        }
        DatasetNode node = nodes[0];
        if (string.IsNullOrWhiteSpace(node.Folder))
        {
            return "Select the Dataset node and set its 'Folder' - where the data set is written.";
        }
        IReadOnlyList<string> classes = node.Classes;
        if (classes.Count == 0 || node.ClassName.IndexOfAny(['\r', '\n']) >= 0)
        {
            return "Dataset node: 'Classes' must name at least one class on one line, e.g. fire, smoke.";
        }
        if (classes.GroupBy(c => c, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } twice)
        {
            return $"Dataset node: the class '{twice.Key}' is listed twice.";
        }
        string? background = node.Format == DatasetFormat.Classification ? DatasetNode.BackgroundOf(node.BackgroundClass) : null;
        if (node.Format == DatasetFormat.Classification)
        {
            // The class names become folder names.
            foreach (string name in background is null ? classes : [.. classes, background])
            {
                if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Trim('.').Length == 0 || name.IndexOfAny(['/', '\\', ':']) >= 0)
                {
                    return $"Dataset node: '{name}' cannot be a folder name (classification writes one folder per class).";
                }
            }
            if (background is not null && classes.Contains(background, StringComparer.OrdinalIgnoreCase))
            {
                return $"Dataset node: the background class '{background}' is also one of the classes.";
            }
        }
        if (snapshot.GetInputConnection(node.Id, DatasetNode.ImagePort) is not { } image)
        {
            return "Dataset node: connect its Image input - the picture saved into the data set.";
        }
        // Class inputs are optional, but a data set without any objects at all is surely a forgotten wire.
        List<OutputRef?> objects = node.ClassInputs
            .Select(port => snapshot.GetInputConnection(node.Id, port.Id) is { } wire
                ? new OutputRef(wire.SourceNodeId, wire.SourcePortId)
                : (OutputRef?)null)
            .ToList();
        if (objects.All(o => o is null))
        {
            return "Dataset node: connect the objects (labels) of at least one class.";
        }

        var export = new DatasetExport(node.Id, new OutputRef(image.SourceNodeId, image.SourcePortId),
            objects, Path.GetFullPath(node.Folder), node.Format, node.Shapes, classes, node.ImageFormat,
            PlanSplit(items.Count, node.ValidationPercent, node.KeepTogether, node.Seed))
        {
            Copies = node.AugmentCopies,
            Augment = node.AugmentCopies > 0 ? node.AugmentSettings() : null,
            Seed = node.Seed,
            Corrections = node.ParsedCorrections,
            Background = background
        };

        // "a_aug1" is the name of a copy of "a": a source file of that very name would be overwritten by it.
        if (export.Copies > 0)
        {
            var stems = new HashSet<string>(items.Select(DatasetExport.StemOf), StringComparer.OrdinalIgnoreCase);
            foreach (string stem in stems)
            {
                for (int copy = 1; copy <= export.Copies; copy++)
                {
                    if (stems.Contains(DatasetExport.CopyStem(stem, copy)))
                    {
                        return $"Dataset node: '{DatasetExport.CopyStem(stem, copy)}' is both an image and the name of an " +
                               $"augmented copy of '{stem}'. Rename it, or change 'Batch: file name' on the Output node.";
                    }
                }
            }
        }

        // The run replaces files in the data set's image folders - overwrites them, and deletes the same name in the
        // other split or in another format (DatasetWriter). A source lying there would be lost.
        if (items.FirstOrDefault(item => export.ReplacesFilesIn(Path.GetDirectoryName(Path.GetFullPath(item.SourcePath))!)) is { } inside)
        {
            return $"Dataset node: the source images are inside the data set ('{Path.GetDirectoryName(Path.GetFullPath(inside.SourcePath))}'), " +
                   "where the run replaces and deletes files of the same names. Use another folder for the data set.";
        }
        dataset = export;
        return null;
    }

    /// <summary>
    /// Which items go to validation: the items are cut into groups of <paramref name="keepTogether"/> consecutive
    /// ones, and a seeded shuffle picks the validation groups - exactly round(groups * percent / 100) of them.
    /// </summary>
    /// <remarks>
    /// An exact count instead of a coin flip per group: with 30 frames and 20 %, coin flips could easily give 2 or 11
    /// validation frames. At least one group stays in train, and a non-zero share gives at least one val group
    /// (when there are two or more groups) - a split with an empty side is never what was asked for.
    /// </remarks>
    public static IReadOnlyList<bool> PlanSplit(int count, int percent, int keepTogether, int seed)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(keepTogether, 1);
        int groups = (count + keepTogether - 1) / keepTogether;
        int validation = (int)Math.Round(groups * Math.Clamp(percent, 0, 100) / 100.0, MidpointRounding.AwayFromZero);
        if (percent > 0 && validation == 0 && groups > 1)
        {
            validation = 1;
        }
        validation = Math.Min(validation, Math.Max(groups - 1, 0));

        // Fisher-Yates with a seeded Random: System.Random with a seed gives the same sequence on every machine
        // and .NET version (the seeded algorithm is kept unchanged for compatibility).
        int[] order = Enumerable.Range(0, groups).ToArray();
        var random = new Random(seed);
        for (int i = order.Length - 1; i > 0; i--)
        {
            int j = random.Next(i + 1);
            (order[i], order[j]) = (order[j], order[i]);
        }
        var isValidationGroup = new bool[groups];
        foreach (int group in order.Take(validation))
        {
            isValidationGroup[group] = true;
        }
        return Enumerable.Range(0, count).Select(i => isValidationGroup[i / keepTogether]).ToList();
    }

    /// <summary>
    /// Every Table output gets its own file: "objects.csv" when there is one, "objects - Object features #2.csv"
    /// style names when there are more. The columns come from the node (ITableProducer), before running.
    /// </summary>
    private static IReadOnlyList<TableExport> TableExports(GraphSnapshot snapshot, string outputFolder)
    {
        var producers = snapshot.Nodes
            .SelectMany(node => node.Outputs.Where(p => p.Type == PortType.Table).Select(port => (Node: node, Port: port)))
            .ToList();
        var exports = new List<TableExport>();
        for (int i = 0; i < producers.Count; i++)
        {
            (Node node, PortDefinition port) = producers[i];
            if (node is not ITableProducer producer)
            {
                // A programming error in the node class (a contract test guards it), not a user error.
                throw new InvalidOperationException($"'{node.GetType().Name}' has a Table output but does not implement ITableProducer.");
            }
            string name = producers.Count == 1 ? "objects.csv" : $"objects - {DisplayNameOf(node)} #{i + 1}.csv";
            exports.Add(new TableExport(new OutputRef(node.Id, port.Id), Path.Combine(outputFolder, name),
                producer.GetTableColumns(port.Id)));
        }
        return exports;
    }

    /// <summary>Output path of every file; rejects names that collide or would overwrite a source image.</summary>
    /// <param name="savesResults">False: the paths are only names (nothing is written there), so they cannot overwrite a source.</param>
    private static string? PlanItems(IReadOnlyList<(string Path, int? Frame)> sources, OutputNode output, string outputFolder,
        bool savesResults, out List<BatchItem> items)
    {
        IReadOnlyList<string> files = sources.Select(s => s.Path).ToList();
        items = new List<BatchItem>(files.Count);
        string pattern = output.FileName;
        if (string.IsNullOrWhiteSpace(pattern))
        {
            return "Output node: 'Batch: file name' is empty.";
        }

        // Windows file systems ignore case ("A.png" = "a.png"); comparing without case is the safe choice
        // everywhere - on Linux it may reject a few names that would actually work, never the other way.
        var sourcePaths = new HashSet<string>(files.Select(Path.GetFullPath), StringComparer.OrdinalIgnoreCase);
        var usedBy = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        // {index} is padded to the number of digits of the count (01..24), so the results sort correctly;
        // a frame number to the digits of the last frame.
        int digits = files.Count.ToString().Length;
        int frameDigits = sources.Count > 0 && sources[^1].Frame is { } lastFrame ? lastFrame.ToString().Length : 1;

        for (int i = 0; i < files.Count; i++)
        {
            string name = FormatName(pattern, files[i], i + 1, digits, sources[i].Frame, frameDigits);
            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                return $"Output node: the file name '{name}' contains characters that are not allowed in file names.";
            }

            // A video result has no image files: the extension only completes the planned name (the data set uses the stem).
            string path = Path.Combine(outputFolder, name + ExtensionOf(ResultFormats.ToImageFormat(output.Format) ?? OutputFormat.Png));
            if (savesResults && sourcePaths.Contains(path))
            {
                return $"Saving '{Path.GetFileName(files[i])}' as '{path}' would overwrite a source image. " +
                       "Use another folder or a different file name.";
            }
            if (!usedBy.TryAdd(path, files[i]))
            {
                return $"'{Path.GetFileName(usedBy[path])}' and '{Path.GetFileName(files[i])}' would both be saved as " +
                       $"'{Path.GetFileName(path)}'. Add {{ext}} or {{index}} to 'Batch: file name'.";
            }
            items.Add(new BatchItem(i, files[i], path) { Frame = sources[i].Frame });
        }
        return null;
    }

    /// <summary>
    /// The output file name (without extension) for an item: "{name}_mask" for "C:\in\cell.tif" (item 3 of 24) ->
    /// "cell_mask"; {index} -> "03", {ext} -> "tif". For a video frame {name} is the video's name with the frame
    /// number ("clip_0120"), so the default pattern gives every frame its own file; {frame} is the number alone.
    /// </summary>
    public static string FormatName(string pattern, string sourcePath, int index, int digits, int? frame = null,
        int frameDigits = 1)
    {
        string stem = Path.GetFileNameWithoutExtension(sourcePath);
        string frameText = frame?.ToString().PadLeft(frameDigits, '0') ?? "";
        return pattern
            .Replace("{name}", frame is null ? stem : $"{stem}_{frameText}", StringComparison.Ordinal)
            .Replace("{ext}", Path.GetExtension(sourcePath).TrimStart('.'), StringComparison.Ordinal)
            .Replace("{index}", index.ToString().PadLeft(digits, '0'), StringComparison.Ordinal)
            .Replace("{frame}", frameText, StringComparison.Ordinal);
    }

    public static string ExtensionOf(OutputFormat format) => format switch
    {
        OutputFormat.Png => ".png",
        OutputFormat.Jpeg => ".jpg",
        OutputFormat.Tiff => ".tiff",
        OutputFormat.Bmp => ".bmp",
        _ => throw new ArgumentOutOfRangeException(nameof(format), format, null)
    };

    /// <summary>The name the palette shows: the [Node] attribute on the class ("Measure objects").</summary>
    internal static string DisplayNameOf(Node node) =>
        node.GetType().GetCustomAttribute<NodeAttribute>()?.DisplayName ?? node.GetType().Name;

    /// <summary>
    /// Every Number output in the graph becomes a column, in the order of the nodes in the graph.
    /// Nodes of the same kind are numbered ("Measure objects #2 / Objects") so headers stay unique.
    /// </summary>
    internal static IReadOnlyList<MeasurementColumn> MeasurementColumns(GraphSnapshot snapshot)
    {
        var columns = new List<MeasurementColumn>();
        var seen = new Dictionary<string, int>();
        List<Node> nodesWithNumbers = snapshot.Nodes.Where(n => n.Outputs.Any(p => p.Type == PortType.Number)).ToList();

        foreach (Node node in nodesWithNumbers)
        {
            string name = DisplayNameOf(node);
            int number = seen[name] = seen.GetValueOrDefault(name) + 1;
            bool repeated = nodesWithNumbers.Count(n => n.GetType() == node.GetType()) > 1;
            string label = repeated ? $"{name} #{number}" : name;

            foreach (PortDefinition port in node.Outputs.Where(p => p.Type == PortType.Number))
            {
                columns.Add(new MeasurementColumn(new OutputRef(node.Id, port.Id), $"{label} / {port.DisplayName}"));
            }
        }
        return columns;
    }
}
