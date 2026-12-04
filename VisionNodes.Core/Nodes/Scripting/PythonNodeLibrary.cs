using System.Text.Json;
using VisionNodes.Core.Serialization;

namespace VisionNodes.Core.Nodes.Scripting;

/// <summary>
/// A Python node the user saved for later ("Save as Python node..."): everything that makes it this step - its name,
/// ports, code and the values of its variables. Listed under Scripting in the palette; inserting it makes a new node.
/// </summary>
public sealed record SavedPythonNode(string Name, string Description, string Signature, string Code, string VariableValues,
    ColorOrder Colors, int TimeLimit)
{
    /// <summary>What the node is now, under a name and a description.</summary>
    public static SavedPythonNode From(PythonNode node, string name, string description) =>
        new(name, description, node.Signature, node.Code, node.VariableValues, node.Colors, node.TimeLimit);

    /// <summary>
    /// A new node like the saved one. The code runs only if it is approved - as always: code the user saved from a
    /// node is (its approval is kept by its SHA-256), a file put into the folder by someone else is not.
    /// </summary>
    public PythonNode CreateNode() => new()
    {
        Title = Name, Signature = Signature, Code = Code, VariableValues = VariableValues, Colors = Colors, TimeLimit = TimeLimit
    };
}

/// <summary>
/// The user's own Python nodes: one JSON file per node (*.vnpython) in a folder of their own - like the user's
/// templates (UserTemplateStore), with the same rules: the name is inside the file, the file name only a safe version
/// of it; no cache (the folder is read again, it may change behind our back); names compared ignoring case.
/// </summary>
public sealed class PythonNodeLibrary(string folder)
{
    public const string Extension = ".vnpython";

    public const int MaxNameLength = 80;

    private const int FormatVersion = 1;

    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    /// <summary>Where the files are (created on the first save).</summary>
    public string Folder { get; } = folder;

    /// <summary>All saved nodes, by name. A file that cannot be read is skipped and described in the warnings.</summary>
    public IReadOnlyList<SavedPythonNode> LoadAll(ICollection<string>? warnings = null) =>
        Scan(warnings).Select(e => e.Node).OrderBy(n => n.Name, Names).ToList();

    public bool Exists(string name) => Find(name) is not null;

    /// <summary>A usable name: trimmed, not empty, not too long.</summary>
    /// <exception cref="ArgumentException">Empty or too long - in words for the user.</exception>
    public static string CleanName(string? name)
    {
        string clean = (name ?? "").Trim();
        if (clean.Length == 0)
        {
            throw new ArgumentException("A Python node needs a name.", nameof(name));
        }
        if (clean.Length > MaxNameLength)
        {
            throw new ArgumentException($"The name is too long (at most {MaxNameLength} characters).", nameof(name));
        }
        return clean;
    }

    /// <summary>Saves the node; one with the same name (ignoring case) is REPLACED.</summary>
    /// <exception cref="IOException">The folder or file cannot be written.</exception>
    public void Save(SavedPythonNode node)
    {
        string name = CleanName(node.Name);
        Write(Find(name)?.Path ?? NewFilePath(name), node with { Name = name });
    }

    /// <summary>Deletes the saved node; false if there is none of that name.</summary>
    public bool Delete(string name)
    {
        if (Find(name) is not { } entry)
        {
            return false;
        }
        File.Delete(entry.Path);
        return true;
    }

    /// <summary>Gives a saved node a new name (its content stays).</summary>
    /// <exception cref="InvalidOperationException">No node <paramref name="oldName"/>, or <paramref name="newName"/> is taken.</exception>
    public void Rename(string oldName, string newName)
    {
        string name = CleanName(newName);
        Entry entry = Find(oldName) ?? throw new InvalidOperationException($"There is no Python node '{oldName}'.");
        if (Find(name) is { } other && other.Path != entry.Path)
        {
            throw new InvalidOperationException($"A Python node named '{name}' already exists.");
        }
        // The new file first, the old one deleted after: if writing fails, nothing is lost.
        string path = Names.Equals(entry.Node.Name, name) ? entry.Path : NewFilePath(name);
        Write(path, entry.Node with { Name = name });
        if (path != entry.Path)
        {
            File.Delete(entry.Path);
        }
    }

    private Entry? Find(string name) => Scan(warnings: null).FirstOrDefault(e => Names.Equals(e.Node.Name, name.Trim()));

    private IEnumerable<Entry> Scan(ICollection<string>? warnings)
    {
        if (!Directory.Exists(Folder))
        {
            yield break;
        }
        foreach (string path in Directory.EnumerateFiles(Folder, "*" + Extension).Order(StringComparer.Ordinal))
        {
            SavedPythonNode? node = null;
            try
            {
                Document? document = JsonSerializer.Deserialize<Document>(File.ReadAllText(path), GraphJsonOptions.Instance);
                if (document is { Name.Length: > 0, Signature: not null, Code: not null } && document.FormatVersion <= FormatVersion)
                {
                    node = new SavedPythonNode(document.Name, document.Description ?? "", document.Signature, document.Code,
                        document.Variables ?? "", document.Colors, Math.Clamp(document.TimeLimit, 1, 600));
                }
                else
                {
                    warnings?.Add($"{Path.GetFileName(path)}: not a Python node this version can read.");
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                warnings?.Add($"{Path.GetFileName(path)}: {ex.Message}");
            }
            if (node is not null)
            {
                yield return new Entry(path, node);
            }
        }
    }

    /// <summary>A file name for a NEW node: the name with characters not allowed in file names replaced, made unique.</summary>
    private string NewFilePath(string name)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        string safe = new string(name.Select(c => invalid.Contains(c) || c is '/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|' ? '_' : c).ToArray())
            .Trim().TrimEnd('.');
        if (safe.Length == 0)
        {
            safe = "python-node";
        }
        string path = Path.Combine(Folder, safe + Extension);
        for (int counter = 2; File.Exists(path); counter++)
        {
            path = Path.Combine(Folder, $"{safe} ({counter}){Extension}");
        }
        return path;
    }

    /// <summary>Writes atomically: a temporary file, then a rename over the target.</summary>
    private void Write(string path, SavedPythonNode node)
    {
        Directory.CreateDirectory(Folder);
        var document = new Document(FormatVersion, node.Name, node.Description, node.Signature, node.Code, node.VariableValues,
            node.Colors, node.TimeLimit);
        string temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(document, GraphJsonOptions.Instance));
        File.Move(temporary, path, overwrite: true);
    }

    /// <summary>The file's content. The code is plain text in it: readable, and a change is visible in a diff.</summary>
    private sealed record Document(int FormatVersion, string Name, string? Description, string? Signature, string? Code,
        string? Variables, ColorOrder Colors, int TimeLimit);

    private sealed record Entry(string Path, SavedPythonNode Node);
}
