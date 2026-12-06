using System;
using System.IO;
using System.Text.Json;
using Avalonia;
using Avalonia.Styling;

namespace VisionNodes.App.Services;

/// <summary>The look of the app (View > Theme).</summary>
public enum AppTheme
{
    /// <summary>Follows the system's light / dark setting (also when it changes while the app runs).</summary>
    System,
    Light,
    Dark,

    /// <summary>Black background, white text and borders, yellow accent (a variant of Dark, see HighContrastTheme).</summary>
    HighContrast
}

/// <summary>
/// Switches the theme of the whole app at once and remembers the choice between sessions (settings.json in the
/// user's settings folder, next to the recent projects).
/// </summary>
/// <remarks>
/// <para>
/// Avalonia picks every themed resource by the application's RequestedThemeVariant: changing it restyles all open
/// windows at once, no restart. High contrast is a CUSTOM variant that inherits Dark: a resource it does not define
/// itself comes from Dark. Its own colours are derived from Dark's by HighContrastTheme (App.axaml can override
/// single ones).
/// </para>
/// <para>
/// Like the recent projects list, a convenience: a missing or broken file means "System", a failed save is ignored.
/// </para>
/// </remarks>
public sealed class ThemeService
{
    /// <summary>The high-contrast variant; its colours come from HighContrastTheme.</summary>
    public static ThemeVariant HighContrast { get; } = new("HighContrast", ThemeVariant.Dark);

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private readonly string _file;

    public ThemeService(string settingsFolder)
    {
        _file = Path.Combine(settingsFolder, "settings.json");
        Current = Load();
    }

    public AppTheme Current { get; private set; }

    /// <summary>Raised after the theme changed (the menu's check marks follow it).</summary>
    public event EventHandler? Changed;

    /// <summary>The stored choice, applied at start - before the first window, so nothing flashes in another theme.</summary>
    public void ApplyStored() => Apply(Current, save: false);

    public void Set(AppTheme theme) => Apply(theme, save: true);

    private void Apply(AppTheme theme, bool save)
    {
        Current = theme;
        if (Application.Current is { } app)
        {
            if (theme == AppTheme.HighContrast)
            {
                // Its colours are derived from Dark's on first use (see HighContrastTheme), before the switch.
                HighContrastTheme.EnsureBuilt(app);
            }
            app.RequestedThemeVariant = VariantOf(theme);
        }
        if (save)
        {
            Save();
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public static ThemeVariant VariantOf(AppTheme theme) => theme switch
    {
        AppTheme.Light => ThemeVariant.Light,
        AppTheme.Dark => ThemeVariant.Dark,
        AppTheme.HighContrast => HighContrast,
        _ => ThemeVariant.Default
    };

    /// <summary>
    /// Is this variant dark - Dark itself or one built on it (High contrast)? For code that picks its own colours
    /// (syntax highlighting): comparing with ThemeVariant.Dark alone would treat High contrast as light.
    /// </summary>
    public static bool IsDark(ThemeVariant? variant)
    {
        for (ThemeVariant? v = variant; v is not null; v = v.InheritVariant)
        {
            if (v == ThemeVariant.Dark)
            {
                return true;
            }
        }
        return false;
    }

    private AppTheme Load()
    {
        try
        {
            if (File.Exists(_file) && JsonSerializer.Deserialize<Settings>(File.ReadAllText(_file)) is { } settings &&
                Enum.TryParse(settings.Theme, ignoreCase: true, out AppTheme theme) && Enum.IsDefined(theme))
            {
                return theme;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // See remarks: the default instead.
        }
        return AppTheme.System;
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            // The theme's NAME, not its number: the file stays readable and survives reordering the enum.
            File.WriteAllText(_file, JsonSerializer.Serialize(new Settings { Theme = Current.ToString() }, Json));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warning("The theme could not be saved", ex);
        }
    }

    /// <summary>The file's content; more settings can join it later.</summary>
    private sealed class Settings
    {
        public string? Theme { get; set; }
    }
}
