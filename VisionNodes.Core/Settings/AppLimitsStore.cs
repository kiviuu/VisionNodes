using System.Text.Json;
using System.Text.Json.Nodes;
using VisionNodes.Core.IO;

namespace VisionNodes.Core.Settings;

/// <summary>
/// The limits of Tools > Settings, kept in limits.json in the user's settings folder: one object, the user's values
/// by <see cref="Limit.Key"/> - <c>{ "pythonMemoryMB": 4096 }</c>. A limit that is not in it has its default.
/// </summary>
/// <remarks>
/// <para>
/// Reading is lenient, per value: an unknown key (a newer version's limit) or a value that is not a whole number is
/// left out, the rest is used. A file that is not JSON at all means "the defaults" plus <see cref="LoadProblem"/> -
/// the app must start whatever the file holds, and the defaults are safe.
/// </para>
/// <para>
/// Writes go through a temporary file (one step, never half a file), like the Python settings. Thread-safe: the
/// window changes it on the UI thread while evaluations read <see cref="Current"/> on others.
/// </para>
/// </remarks>
public sealed class AppLimitsStore
{
    public const string FileName = "limits.json";

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private readonly string _file;
    private readonly object _gate = new();
    private volatile AppLimits _current;

    /// <param name="folder">The per-user settings folder.</param>
    /// <param name="workstation">The computer the ranges are for (<see cref="Workstation.Current"/> in the app).</param>
    public AppLimitsStore(string folder, Workstation workstation)
    {
        _file = Path.Combine(folder, FileName);
        _current = new AppLimits(workstation, Load(_file, out string? problem));
        LoadProblem = problem;
    }

    /// <summary>The limits in force.</summary>
    public AppLimits Current => _current;

    /// <summary>Why the file could not be read (the defaults are used then), or null.</summary>
    public string? LoadProblem { get; }

    /// <summary>The limits changed: the parts of the app that use them apply the new values.</summary>
    public event EventHandler? Changed;

    /// <summary>
    /// Puts <paramref name="limits"/> in force and saves them. They are in force even when saving fails (the window
    /// says so: they then last until the app ends).
    /// </summary>
    /// <returns>Why they could not be saved, or null.</returns>
    public string? Update(AppLimits limits)
    {
        ArgumentNullException.ThrowIfNull(limits);
        string? problem = null;
        lock (_gate)
        {
            _current = limits;
            try
            {
                Save(_file, limits);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                problem = $"The settings could not be saved ({_file}): {ex.Message}. They apply until VisionNodes ends.";
            }
        }
        Changed?.Invoke(this, EventArgs.Empty);
        return problem;
    }

    private static Dictionary<string, int> Load(string file, out string? problem)
    {
        problem = null;
        var chosen = new Dictionary<string, int>(StringComparer.Ordinal);
        if (!File.Exists(file))
        {
            return chosen;
        }
        try
        {
            if (JsonNode.Parse(FileRetry.Run(() => File.ReadAllText(file))) is not JsonObject values)
            {
                problem = $"The settings ({file}) are not a JSON object; the defaults are used.";
                return chosen;
            }
            foreach ((string key, JsonNode? value) in values)
            {
                // Only whole numbers: "4096", 4096.5, true or an object are not a value of a limit (left out).
                if (value is JsonValue number && number.TryGetValue(out int v))
                {
                    chosen[key] = v;
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            problem = $"The settings ({file}) could not be read: {ex.Message}. The defaults are used.";
            chosen.Clear();
        }
        return chosen;
    }

    private static void Save(string file, AppLimits limits)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        // In the window's order, so the file reads like the window.
        var values = new JsonObject();
        foreach (Limit limit in AppLimits.All.Where(limits.IsChosen))
        {
            values[limit.Key] = limits.Chosen[limit.Key];
        }
        string temporary = file + ".tmp";
        File.WriteAllText(temporary, values.ToJsonString(Json));
        FileRetry.Run(() => File.Move(temporary, file, overwrite: true));
    }
}
