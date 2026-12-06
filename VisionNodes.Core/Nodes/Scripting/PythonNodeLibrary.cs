using System.Text.Json;
using VisionNodes.Core.Scripting;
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

    /// <summary>
    /// Adds a node from a pack (<see cref="PythonNodePack"/>) under <paramref name="choice"/> when its name is taken.
    /// The code is NOT approved by this: it runs only after the user reviews it in the node, like code from a project.
    /// </summary>
    /// <returns>The name it was saved under; null when skipped.</returns>
    /// <exception cref="IOException">The folder or file cannot be written.</exception>
    public string? Import(SavedPythonNode node, ImportChoice choice)
    {
        string name = CleanName(node.Name);
        if (Exists(name))
        {
            switch (choice)
            {
                case ImportChoice.Skip:
                    return null;
                case ImportChoice.KeepBoth:
                    name = UniqueName(name);
                    break;
            }
        }
        Save(node with { Name = name }); // Replace (or a free name): the same as saving over it
        return name;
    }

    /// <summary>"Name", or the first free of "Name (2)", "Name (3)"... - shortened so it stays a valid name.</summary>
    public string UniqueName(string name)
    {
        string clean = CleanName(name);
        if (!Exists(clean))
        {
            return clean;
        }
        HashSet<string> taken = Scan(warnings: null).Select(e => e.Node.Name).ToHashSet(Names);
        for (int counter = 2; ; counter++)
        {
            string suffix = $" ({counter})";
            string candidate = clean[..Math.Min(clean.Length, MaxNameLength - suffix.Length)].TrimEnd() + suffix;
            if (!taken.Contains(candidate))
            {
                return candidate;
            }
        }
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
                SavedPythonNodeDocument? document = JsonSerializer.Deserialize<SavedPythonNodeDocument>(File.ReadAllText(path), GraphJsonOptions.Instance);
                node = document?.ToNode(out _);
                if (node is null)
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
        string temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(SavedPythonNodeDocument.From(node), GraphJsonOptions.Instance));
        File.Move(temporary, path, overwrite: true);
    }

    private sealed record Entry(string Path, SavedPythonNode Node);
}

/// <summary>What to do with an imported node whose name is already taken.</summary>
public enum ImportChoice
{
    /// <summary>Under a free name: "Name (2)".</summary>
    KeepBoth,

    /// <summary>Over the saved node of that name.</summary>
    Replace,

    /// <summary>Not imported.</summary>
    Skip
}

/// <summary>
/// One saved Python node as JSON - a *.vnpython file, and each entry of a *.vnnodes pack. The code is plain text in
/// it: readable, and a change is visible in a diff.
/// </summary>
internal sealed record SavedPythonNodeDocument(int FormatVersion, string? Name, string? Description, string? Signature,
    string? Code, string? Variables, ColorOrder Colors, int TimeLimit)
{
    public const int CurrentVersion = 1;

    public static SavedPythonNodeDocument From(SavedPythonNode node) =>
        new(CurrentVersion, node.Name, node.Description, node.Signature, node.Code, node.VariableValues, node.Colors, node.TimeLimit);

    /// <summary>The node, or null with the reason - a file from somebody else may hold anything.</summary>
    public SavedPythonNode? ToNode(out string? problem)
    {
        problem = FormatVersion > CurrentVersion ? "made by a newer version of VisionNodes"
            : string.IsNullOrWhiteSpace(Name) ? "no name"
            : Name.Trim().Length > PythonNodeLibrary.MaxNameLength ? "the name is too long"
            : Signature is null || Code is null ? "no ports or no code"
            : !Enum.IsDefined(Colors) ? "an unknown colour order"
            : null;
        if (problem is null)
        {
            try
            {
                PythonSignature.Parse(Signature); // the ports must make sense, or the node could not even be inserted
            }
            catch (FormatException ex)
            {
                problem = ex.Message;
            }
        }
        return problem is null
            ? new SavedPythonNode(Name!.Trim(), Description ?? "", Signature!, Code!, Variables ?? "", Colors, Math.Clamp(TimeLimit, 1, 600))
            : null;
    }
}
