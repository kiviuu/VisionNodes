using System.Text.Json;
using System.Text.Json.Nodes;
using VisionNodes.Core.IO;

namespace VisionNodes.Core.Settings;

/// <summary>
/// settings.json in the user's settings folder: the app's settings in one file, one section per part -
/// <c>{ "Theme": "Dark", "Limits": { "pythonMemoryMB": 4096 } }</c>. Each part reads and writes only its own section.
/// </summary>
/// <remarks>
/// <para>
/// Why sections and not one class with every setting: the theme lives in the App (Avalonia), the limits in Core - one
/// class would tie Core to the UI. A section is plain JSON, its owner decides what it means.
/// </para>
/// <para>
/// A write reads the file, replaces its section and writes it all back through a temporary file (one step, never half
/// a file). One instance per file, shared by its parts: the lock keeps two writes from losing each other's section.
/// The other folders of the app (python-settings.json, templates, autosave) stay where they are - they are data, not
/// settings of the window.
/// </para>
/// </remarks>
public sealed class SettingsFile
{
    public const string FileName = "settings.json";

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private readonly object _gate = new();

    /// <param name="folder">The per-user settings folder.</param>
    public SettingsFile(string folder)
    {
        FilePath = System.IO.Path.Combine(folder, FileName);
    }

    public string FilePath { get; }

    /// <summary>A section, or null when the file or the section is missing.</summary>
    /// <param name="problem">Why the file could not be read (null then too), or null.</param>
    public JsonNode? Read(string section, out string? problem)
    {
        lock (_gate)
        {
            JsonObject? all = ReadAll(out problem);
            return all?[section]?.DeepClone(); // a copy: the caller may keep or change it
        }
    }

    /// <summary>Replaces one section (null removes it); the others stay as they are.</summary>
    /// <exception cref="IOException">The file could not be written.</exception>
    /// <exception cref="UnauthorizedAccessException">The folder or the file may not be written.</exception>
    public void Write(string section, JsonNode? value)
    {
        lock (_gate)
        {
            // A file that cannot be parsed is replaced: what it held could not be used anyway. One that cannot be
            // READ (locked, no permission) stops the write instead - the other sections are still in it.
            JsonObject all = ReadAll(out _, throwOnIo: true) ?? new JsonObject();
            if (value is null)
            {
                all.Remove(section);
            }
            else
            {
                all[section] = value.DeepClone();
            }
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(FilePath)!);
            string temporary = FilePath + ".tmp";
            File.WriteAllText(temporary, all.ToJsonString(Json));
            FileRetry.Run(() => File.Move(temporary, FilePath, overwrite: true));
        }
    }

    /// <summary>Under the lock. Null for a missing file, and for one that is not a JSON object (with a problem).</summary>
    private JsonObject? ReadAll(out string? problem, bool throwOnIo = false)
    {
        problem = null;
        if (!File.Exists(FilePath))
        {
            return null;
        }
        try
        {
            if (JsonNode.Parse(FileRetry.Run(() => File.ReadAllText(FilePath))) is JsonObject all)
            {
                return all;
            }
            problem = $"The settings ({FilePath}) are not a JSON object.";
        }
        catch (JsonException ex)
        {
            problem = $"The settings ({FilePath}) could not be read: {ex.Message}";
        }
        catch (Exception ex) when (!throwOnIo && ex is IOException or UnauthorizedAccessException)
        {
            problem = $"The settings ({FilePath}) could not be read: {ex.Message}";
        }
        return null;
    }
}
