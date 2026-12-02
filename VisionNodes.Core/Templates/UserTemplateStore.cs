using System.Text.Json;
using VisionNodes.Core.Serialization;

namespace VisionNodes.Core.Templates;

/// <summary>
/// The user's own templates: one JSON file per template (*.vntemplate) in a folder of their own - separate
/// from the built-in templates, which are part of the program.
/// </summary>
/// <remarks>
/// <para>
/// The NAME is stored inside the file; the file name is only a "safe" version of it (characters that are not
/// allowed in file names replaced). So a name may contain anything, two names that look alike as files
/// ("a/b", "a_b") still get two files, and renaming means writing the file under a new name.
/// </para>
/// <para>
/// No cache: every call reads the folder again. There are a few dozen small files at most, and the folder
/// may change behind our back (the user copies a template in from another computer) - reading it again is
/// both simpler and always right. Names are compared ignoring case, as on Windows and macOS file systems.
/// </para>
/// </remarks>
public sealed class UserTemplateStore(string folder)
{
    public const string Extension = ".vntemplate";

    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    /// <summary>Where the files are (created on the first save).</summary>
    public string Folder { get; } = folder;

    /// <summary>
    /// All templates, sorted by name. A file that cannot be read is skipped and described in
    /// <paramref name="warnings"/> - one broken file must not hide all the others.
    /// </summary>
    public IReadOnlyList<PipelineTemplate> LoadAll(ICollection<string>? warnings = null) =>
        Scan(warnings).Select(entry => entry.Template).OrderBy(t => t.Name, Names).ToList();

    public bool Exists(string name) => Find(name) is not null;

    /// <summary>
    /// Saves the template; one with the same name (ignoring case) is REPLACED - its file is overwritten.
    /// </summary>
    /// <exception cref="IOException">The folder or file cannot be written.</exception>
    public void Save(PipelineTemplate template)
    {
        ArgumentNullException.ThrowIfNull(template);
        string name = TemplateFactory.CleanName(template.Name);
        string path = Find(name)?.Path ?? NewFilePath(name);
        Write(path, TemplateDocument.From(template with { Name = name }));
    }

    /// <summary>Deletes the template; false if there is none of that name.</summary>
    public bool Delete(string name)
    {
        if (Find(name) is not { } entry)
        {
            return false;
        }
        File.Delete(entry.Path);
        return true;
    }

    /// <summary>Gives a template a new name (its content stays).</summary>
    /// <exception cref="InvalidOperationException">No template <paramref name="oldName"/>, or <paramref name="newName"/> is taken.</exception>
    public void Rename(string oldName, string newName)
    {
        string name = TemplateFactory.CleanName(newName);
        Entry entry = Find(oldName) ?? throw new InvalidOperationException($"There is no template '{oldName}'.");
        if (Find(name) is { } other && other.Path != entry.Path)
        {
            throw new InvalidOperationException($"A template named '{name}' already exists.");
        }

        // Write the new file FIRST, delete the old one after: if writing fails, nothing is lost.
        // Only the case changed ("blur" -> "Blur")? Then the file name may stay - and must (it is the same file).
        string path = Names.Equals(entry.Template.Name, name) ? entry.Path : NewFilePath(name);
        Write(path, TemplateDocument.From(entry.Template with { Name = name }));
        if (path != entry.Path)
        {
            File.Delete(entry.Path);
        }
    }

    private Entry? Find(string name) => Scan(warnings: null).FirstOrDefault(e => Names.Equals(e.Template.Name, name.Trim()));

    private IEnumerable<Entry> Scan(ICollection<string>? warnings)
    {
        if (!Directory.Exists(Folder))
        {
            yield break; // nothing saved yet
        }
        foreach (string path in Directory.EnumerateFiles(Folder, "*" + Extension).Order(StringComparer.Ordinal))
        {
            PipelineTemplate? template = null;
            try
            {
                TemplateDocument? document = JsonSerializer.Deserialize<TemplateDocument>(File.ReadAllText(path), GraphJsonOptions.Instance);
                if (document is { Name.Length: > 0 } && document.FormatVersion <= TemplateDocument.CurrentFormatVersion)
                {
                    template = document.ToTemplate();
                }
                else
                {
                    warnings?.Add($"{Path.GetFileName(path)}: not a template this version can read.");
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                warnings?.Add($"{Path.GetFileName(path)}: {ex.Message}");
            }
            if (template is not null)
            {
                yield return new Entry(path, template);
            }
        }
    }

    /// <summary>A file name for a NEW template: the name with forbidden characters replaced, made unique.</summary>
    private string NewFilePath(string name)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        // '/' and '\' are invalid on every system we run on, ':' and friends only on Windows - replace them all,
        // so a template folder copied from Linux to Windows still works.
        string safe = new string(name.Select(c => invalid.Contains(c) || c is '/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|' ? '_' : c).ToArray())
            .Trim().TrimEnd('.');
        if (safe.Length == 0)
        {
            safe = "template";
        }
        string path = Path.Combine(Folder, safe + Extension);
        for (int counter = 2; File.Exists(path); counter++)
        {
            path = Path.Combine(Folder, $"{safe} ({counter}){Extension}");
        }
        return path;
    }

    /// <summary>
    /// Writes atomically: a temporary file first, then a rename over the target - a crash mid-write never
    /// leaves a half-written template (the same idea as GraphDocumentFile for projects).
    /// </summary>
    private void Write(string path, TemplateDocument document)
    {
        Directory.CreateDirectory(Folder);
        string temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(document, GraphJsonOptions.Instance));
        File.Move(temporary, path, overwrite: true);
    }

    private sealed record Entry(string Path, PipelineTemplate Template);
}
