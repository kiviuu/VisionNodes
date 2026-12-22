using VisionNodes.Core.Evaluation;
using VisionNodes.Core.IO;
using VisionNodes.Core.Model;

namespace VisionNodes.Core.Nodes.IO;

/// <summary>
/// The input of a batch run: every image of a folder. In the editor it shows ONE of them
/// (Preview #), so the pipeline can be built and tuned on real data first.
/// </summary>
/// <remarks>
/// <para>
/// The node itself never loops over the files. The batch runner does: for every file it takes a copy of
/// the graph snapshot in which this node's <see cref="BatchFile"/> is set, and evaluates that copy.
/// Each image therefore has its own node instance, and the node stays free of per-run state - which
/// is what makes processing several images at the same time safe.
/// </para>
/// <para>
/// Order: files sorted by name (ordinal, ignoring case), so "Preview #3" and row 3 of the CSV always
/// mean the same file. Note: plain sorting puts "img10" before "img2"; name files with leading zeros.
/// </para>
/// </remarks>
[Node("io.image-folder", "Image folder", Category = "Input/Output",
    Description = "All images of a folder: a batch run processes each of them, the editor previews one.")]
public sealed class ImageFolderNode : Node, IFileSource
{
    public const string OutputPort = "out";

    public ImageFolderNode()
    {
        AddOutput(OutputPort, "Image", PortType.Image);
    }

    [Param("Folder", Kind = ParamKind.FolderPath)]
    public string? Folder
    {
        get => _folder;
        set => SetParameter(ref _folder, value);
    }
    private string? _folder;

    [Param("Filter", Description = "File patterns separated by ';', e.g. \"*.png;scan_*.jpg\". Empty = all images.")]
    public string Filter
    {
        get => _filter;
        set => SetParameter(ref _filter, value);
    }
    private string _filter = "";

    [Param("16-bit images",
        Description = "How an image with 16 bits per value (microscopy, thermal TIFF / PNG) becomes 8 bits. 8-bit images are not changed.")]
    public DeepImageConversion DeepImages
    {
        get => _deepImages;
        set => SetParameter(ref _deepImages, value);
    }
    private DeepImageConversion _deepImages = DeepImageConversion.Stretch;

    // Min without Max: no slider (the number of files is not known in advance), only the number box.
    [Param("Preview #", Min = 1, Description = "Which image of the folder the editor shows (1 = first).")]
    public int PreviewIndex
    {
        get => _previewIndex;
        set => SetParameter(ref _previewIndex, value);
    }
    private int _previewIndex = 1;

    /// <summary>
    /// The file to process in a batch run; null in the editor. NOT a [Param]: never saved, never shown -
    /// only the batch runner sets it, on its private copy of the node. It still goes through
    /// SetParameter, so the copy gets a new Version and the evaluation cache recomputes it.
    /// </summary>
    internal string? BatchFile
    {
        get => _batchFile;
        set => SetParameter(ref _batchFile, value);
    }
    private string? _batchFile;

    /// <summary>The images of <see cref="Folder"/> that match <see cref="Filter"/>, sorted by name.</summary>
    /// <exception cref="InvalidOperationException">No folder selected.</exception>
    /// <exception cref="DirectoryNotFoundException">The folder does not exist.</exception>
    public IReadOnlyList<string> GetFiles() => ListFiles(Folder, Filter);

    /// <summary>The images of <paramref name="folder"/> that match <paramref name="filter"/>, sorted by name (see <see cref="GetFiles"/>).</summary>
    /// <exception cref="InvalidOperationException">No folder selected.</exception>
    /// <exception cref="DirectoryNotFoundException">The folder does not exist.</exception>
    public static IReadOnlyList<string> ListFiles(string? folder, string filter)
    {
        if (string.IsNullOrWhiteSpace(folder))
        {
            throw new InvalidOperationException("No folder selected.");
        }
        if (!Directory.Exists(folder))
        {
            throw new DirectoryNotFoundException($"Folder '{folder}' does not exist.");
        }

        string[] patterns = filter.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        IEnumerable<string> files = patterns.Length == 0
            ? Directory.EnumerateFiles(folder).Where(ImageFile.HasImageExtension)
            // Distinct: a file matching two patterns ("*.png;a*") is still one image.
            : patterns.SelectMany(pattern => Directory.EnumerateFiles(folder, pattern)).Distinct();

        return files.Order(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public string? GetFileStamp() => FileStamp.Of(BatchFile ?? PreviewFile());

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        string path = BatchFile ?? PreviewFile();
        outputs.SetImage(OutputPort, ImageFile.Load(path, DeepImages));
    }

    private string PreviewFile() => PreviewFile(Folder, Filter, PreviewIndex);

    /// <summary>The image the editor shows: number <paramref name="index"/> (1 = first) of the folder.</summary>
    /// <exception cref="InvalidOperationException">No folder, no images, or no image of that number.</exception>
    internal static string PreviewFile(string? folder, string filter, int index)
    {
        IReadOnlyList<string> files = ListFiles(folder, filter);
        if (files.Count == 0)
        {
            throw new InvalidOperationException("The folder contains no matching images.");
        }
        if (index < 1 || index > files.Count)
        {
            throw new InvalidOperationException($"Preview # must be between 1 and {files.Count} (images in the folder).");
        }
        return files[index - 1];
    }
}
