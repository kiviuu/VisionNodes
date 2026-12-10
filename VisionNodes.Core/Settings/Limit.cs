namespace VisionNodes.Core.Settings;

/// <summary>What one limit allows on one computer: the range offered and the value used when the user chose none.</summary>
/// <param name="Basis">Why the range ends where it ends, for the user ("up to half of this computer's 32 GB of memory").</param>
public sealed record LimitRange(int Minimum, int Maximum, int Default, string Basis);

/// <summary>
/// One limit of Tools > Settings: its name, unit and description for the window, and how its range follows the
/// computer. Only definitions - the values are in <see cref="AppLimits"/>.
/// </summary>
/// <remarks>
/// The window is built from <see cref="AppLimits.All"/>, so a new limit is one definition there (and its use) - the
/// panel, the file and the help's list cannot forget it.
/// </remarks>
public sealed class Limit
{
    private readonly Func<Workstation, (int Minimum, int Maximum, int Default, string Basis)> _range;

    internal Limit(string key, string group, string name, string unit, int step, string description,
        Func<Workstation, (int Minimum, int Maximum, int Default, string Basis)> range)
    {
        Key = key;
        Group = group;
        Name = name;
        Unit = unit;
        Step = step;
        Description = description;
        _range = range;
    }

    /// <summary>Its name in the settings file (camelCase; never change it - stored values would be lost).</summary>
    public string Key { get; }

    /// <summary>The section of the window.</summary>
    public string Group { get; }

    public string Name { get; }

    /// <summary>"MB", "s" or "" for a count.</summary>
    public string Unit { get; }

    /// <summary>The step of the arrows in the window.</summary>
    public int Step { get; }

    /// <summary>What it limits and what happens at the limit - shown under the name.</summary>
    public string Description { get; }

    /// <summary>The range on <paramref name="workstation"/>; the default always lies inside it.</summary>
    public LimitRange RangeOn(Workstation workstation)
    {
        (int minimum, int maximum, int @default, string basis) = _range(workstation);
        maximum = Math.Max(minimum, maximum); // a very small computer: the range shrinks to its minimum, never inverts
        return new LimitRange(minimum, maximum, Math.Clamp(@default, minimum, maximum), basis);
    }

    public override string ToString() => Key;
}
