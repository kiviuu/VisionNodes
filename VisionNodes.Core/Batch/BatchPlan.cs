using System.Reflection;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.IO;

namespace VisionNodes.Core.Batch;

/// <summary>One image of a batch run: where it comes from and where its result goes.</summary>
/// <param name="Index">0-based position in the run (= row of the CSV).</param>
public sealed record BatchItem(int Index, string SourcePath, string OutputPath);

/// <summary>One CSV column: a Number output of some node, e.g. "Measure objects / Objects".</summary>
public sealed record MeasurementColumn(OutputRef Output, string Header);

/// <summary>A Table output written to its own CSV file (objects.csv): one row per object of every image.</summary>
public sealed record TableExport(OutputRef Output, string FilePath, IReadOnlyList<string> Columns);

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

    private BatchPlan(GraphSnapshot snapshot, Guid sourceNodeId, OutputRef result, string sourceFolder,
        string outputFolder, OutputFormat format, IReadOnlyList<BatchItem> items, string? csvPath,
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

    /// <summary>The output wired into the Output node: the image that is saved.</summary>
    public OutputRef Result { get; }

    public string SourceFolder { get; }

    public string OutputFolder { get; }

    public OutputFormat Format { get; }

    public IReadOnlyList<BatchItem> Items { get; }

    /// <summary>Full path of measurements.csv, or null when the Output node does not ask for it.</summary>
    public string? CsvPath { get; }

    public IReadOnlyList<MeasurementColumn> Columns { get; }

    /// <summary>Per-object tables, each into its own CSV (empty when the Output node does not ask for CSV).</summary>
    public IReadOnlyList<TableExport> Tables { get; }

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

        List<ImageFolderNode> sources = snapshot.Nodes.OfType<ImageFolderNode>().ToList();
        if (sources.Count != 1)
        {
            return sources.Count == 0
                ? "Add an 'Image folder' node: a batch run processes every image of its folder."
                : $"The graph has {sources.Count} 'Image folder' nodes; a batch run needs exactly one.";
        }
        ImageFolderNode source = sources[0];

        List<OutputNode> outputNodes = snapshot.Nodes.OfType<OutputNode>().ToList();
        if (outputNodes.Count != 1)
        {
            return $"A batch run needs exactly one Output node (found {outputNodes.Count}).";
        }
        OutputNode output = outputNodes[0];

        if (string.IsNullOrWhiteSpace(output.Folder))
        {
            return "Select the Output node and set 'Batch: folder' - where the results are saved.";
        }
        if (snapshot.GetInputConnection(output.Id, OutputNode.InputPort) is not { } feeding)
        {
            return "Connect something to the Output node: that image is what a batch run saves.";
        }

        IReadOnlyList<string> files;
        try
        {
            files = source.GetFiles();
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return $"Image folder: {ex.Message}";
        }
        if (files.Count == 0)
        {
            return $"Image folder: no matching images in '{source.Folder}'.";
        }

        string outputFolder = Path.GetFullPath(output.Folder);
        string? problem = PlanItems(files, output, outputFolder, out List<BatchItem> items);
        if (problem is not null)
        {
            return problem;
        }

        plan = new BatchPlan(snapshot, source.Id, new OutputRef(feeding.SourceNodeId, feeding.SourcePortId),
            Path.GetFullPath(source.Folder!), outputFolder, output.Format, items,
            output.WriteCsv ? Path.Combine(outputFolder, CsvFileName) : null, MeasurementColumns(snapshot),
            output.WriteCsv ? TableExports(snapshot, outputFolder) : []);
        return null;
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
    private static string? PlanItems(IReadOnlyList<string> files, OutputNode output, string outputFolder,
        out List<BatchItem> items)
    {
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
        // {index} is padded to the number of digits of the count (01..24), so the results sort correctly.
        int digits = files.Count.ToString().Length;

        for (int i = 0; i < files.Count; i++)
        {
            string name = FormatName(pattern, files[i], i + 1, digits);
            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                return $"Output node: the file name '{name}' contains characters that are not allowed in file names.";
            }

            string path = Path.Combine(outputFolder, name + ExtensionOf(output.Format));
            if (sourcePaths.Contains(path))
            {
                return $"Saving '{Path.GetFileName(files[i])}' as '{path}' would overwrite a source image. " +
                       "Use another folder or a different file name.";
            }
            if (!usedBy.TryAdd(path, files[i]))
            {
                return $"'{Path.GetFileName(usedBy[path])}' and '{Path.GetFileName(files[i])}' would both be saved as " +
                       $"'{Path.GetFileName(path)}'. Add {{ext}} or {{index}} to 'Batch: file name'.";
            }
            items.Add(new BatchItem(i, files[i], path));
        }
        return null;
    }

    /// <summary>"{name}_mask" for "C:\in\cell.tif" (item 3 of 24) -> "cell_mask"; {index} -> "03", {ext} -> "tif".</summary>
    public static string FormatName(string pattern, string sourcePath, int index, int digits) =>
        pattern
            .Replace("{name}", Path.GetFileNameWithoutExtension(sourcePath), StringComparison.Ordinal)
            .Replace("{ext}", Path.GetExtension(sourcePath).TrimStart('.'), StringComparison.Ordinal)
            .Replace("{index}", index.ToString().PadLeft(digits, '0'), StringComparison.Ordinal);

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
    private static IReadOnlyList<MeasurementColumn> MeasurementColumns(GraphSnapshot snapshot)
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
