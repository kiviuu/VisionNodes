using System.Text.Json.Nodes;

namespace VisionNodes.Core.Settings;

/// <summary>
/// The limits of Tools > Settings, kept in the "Limits" section of settings.json (<see cref="SettingsFile"/>): the
/// user's values by <see cref="Limit.Key"/> - <c>"Limits": { "pythonMemoryMB": 4096 }</c>. A limit that is not in it
/// has its default.
/// </summary>
/// <remarks>
/// <para>
/// Reading is lenient, per value: an unknown key (a newer version's limit) or a value that is not a whole number is
/// left out, the rest is used. A file that is not JSON at all means "the defaults" plus <see cref="LoadProblem"/> -
/// the app must start whatever the file holds, and the defaults are safe.
/// </para>
/// <para>Thread-safe: the window changes it on the UI thread while evaluations read <see cref="Current"/> on others.</para>
/// </remarks>
public sealed class AppLimitsStore
{
    /// <summary>The section of settings.json.</summary>
    public const string Section = "Limits";

    private readonly SettingsFile _file;
    private readonly object _gate = new();
    private volatile AppLimits _current;

    /// <param name="file">The app's settings file (shared with the other settings).</param>
    /// <param name="workstation">The computer the ranges are for (<see cref="Workstation.Current"/> in the app).</param>
    public AppLimitsStore(SettingsFile file, Workstation workstation)
    {
        _file = file;
        _current = new AppLimits(workstation, Load(file, out string? problem));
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
            // In the window's order, so the file reads like the window; an empty section is left out.
            var values = new JsonObject();
            foreach (Limit limit in AppLimits.All.Where(limits.IsChosen))
            {
                values[limit.Key] = limits.Chosen[limit.Key];
            }
            try
            {
                _file.Write(Section, values.Count > 0 ? values : null);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                problem = $"The settings could not be saved ({_file.FilePath}): {ex.Message}. They apply until VisionNodes ends.";
            }
        }
        Changed?.Invoke(this, EventArgs.Empty);
        return problem;
    }

    private static Dictionary<string, int> Load(SettingsFile file, out string? problem)
    {
        var chosen = new Dictionary<string, int>(StringComparer.Ordinal);
        JsonNode? section = file.Read(Section, out problem);
        if (problem is not null)
        {
            problem += " The default limits are used.";
            return chosen;
        }
        if (section is not JsonObject values)
        {
            if (section is not null)
            {
                problem = $"The limits in {file.FilePath} are not a JSON object; the defaults are used.";
            }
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
        return chosen;
    }
}
