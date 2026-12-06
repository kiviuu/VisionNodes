using System.Text.Json;
using VisionNodes.Core.Serialization;

namespace VisionNodes.Core.Nodes.Scripting;

/// <summary>What was read from a pack: the usable nodes, and why the others were left out.</summary>
public sealed record PythonNodePackContent(IReadOnlyList<SavedPythonNode> Nodes, IReadOnlyList<string> Warnings);

/// <summary>
/// Several saved Python nodes in one file (*.vnnodes) - to move "My Python nodes" to another computer or share them.
/// One JSON document: a marker, a version and the nodes, each exactly as a *.vnpython file holds it.
/// </summary>
/// <remarks>
/// <para>
/// A pack is DATA from somebody else, read with care: a size limit before anything is parsed, a limit on the number of
/// nodes, every node checked on its own (name, ports, colour order) - a broken one is left out with a warning, the
/// rest still comes in.
/// </para>
/// <para>
/// Nothing here approves code. An imported node's code runs only after the user has reviewed and approved it in the
/// node (PythonCodeTrust, by SHA-256) - unless exactly that code was approved on this computer before.
/// </para>
/// </remarks>
public static class PythonNodePack
{
    public const string Extension = ".vnnodes";

    /// <summary>The marker in the file: a project or some other JSON is recognised as "not a pack".</summary>
    public const string Kind = "VisionNodes Python nodes";

    public const int MaxNodes = 500;

    /// <summary>A pack of code is small; anything bigger is not one (and is not read into memory).</summary>
    public const long MaxFileBytes = 20 * 1024 * 1024;

    private const int FormatVersion = 1;

    /// <summary>Writes the nodes into one pack (atomically: a temporary file, then a rename).</summary>
    /// <exception cref="ArgumentException">No nodes, or too many.</exception>
    /// <exception cref="IOException">The file cannot be written.</exception>
    public static void Write(string path, IReadOnlyList<SavedPythonNode> nodes)
    {
        if (nodes.Count is 0 or > MaxNodes)
        {
            throw new ArgumentException($"A pack holds 1 to {MaxNodes} Python nodes.", nameof(nodes));
        }
        var document = new PackDocument(Kind, FormatVersion, nodes.Select(n => (SavedPythonNodeDocument?)SavedPythonNodeDocument.From(n)).ToList());
        string temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(document, GraphJsonOptions.Instance));
        File.Move(temporary, path, overwrite: true);
    }

    /// <summary>Reads a pack. Nodes with the same name in the pack: the first one counts, the others are warned about.</summary>
    /// <exception cref="InvalidDataException">Not a pack, from a newer version, too big, or without a single usable node.</exception>
    /// <exception cref="IOException">The file cannot be read.</exception>
    public static PythonNodePackContent Read(string path)
    {
        if (new FileInfo(path).Length > MaxFileBytes)
        {
            throw new InvalidDataException($"The file is larger than {MaxFileBytes / 1024 / 1024} MB - not a pack of Python nodes.");
        }
        PackDocument? document;
        try
        {
            document = JsonSerializer.Deserialize<PackDocument>(File.ReadAllText(path), GraphJsonOptions.Instance);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Not a pack of Python nodes: {ex.Message}", ex);
        }
        if (document?.Kind != Kind || document.Nodes is null)
        {
            throw new InvalidDataException("Not a pack of Python nodes (made with Export in My Python nodes).");
        }
        if (document.FormatVersion > FormatVersion)
        {
            throw new InvalidDataException("The pack was made by a newer version of VisionNodes.");
        }
        if (document.Nodes.Count > MaxNodes)
        {
            throw new InvalidDataException($"The pack holds {document.Nodes.Count} nodes; at most {MaxNodes} are read.");
        }

        var nodes = new List<SavedPythonNode>();
        var warnings = new List<string>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < document.Nodes.Count; i++)
        {
            string? problem = "empty";
            SavedPythonNode? node = document.Nodes[i]?.ToNode(out problem);
            if (node is null)
            {
                warnings.Add($"Node {i + 1} left out: {problem?.TrimEnd('.')}."); // the problem may end with its own period
            }
            else if (!names.Add(node.Name))
            {
                warnings.Add($"'{node.Name}' left out: the pack has a node of that name already.");
            }
            else
            {
                nodes.Add(node);
            }
        }
        if (nodes.Count == 0)
        {
            throw new InvalidDataException("The pack has no Python node that can be read." +
                                           (warnings.Count > 0 ? " " + string.Join(" ", warnings) : ""));
        }
        return new PythonNodePackContent(nodes, warnings);
    }

    private sealed record PackDocument(string? Kind, int FormatVersion, List<SavedPythonNodeDocument?>? Nodes);
}
