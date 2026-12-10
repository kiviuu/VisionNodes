using System;
using System.IO;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Styling;
using VisionNodes.Core.Settings;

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
/// Switches the theme of the whole app at once and remembers the choice between sessions (the "Theme" section of
/// settings.json in the user's settings folder - shared with the limits of Tools > Settings, see SettingsFile).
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

    /// <summary>The section of settings.json - the same name the file had when it held only the theme.</summary>
    private const string Section = "Theme";

    private readonly SettingsFile _file;

    public ThemeService(SettingsFile file)
    {
        _file = file;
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
        // A problem with the file is reported by the limits (they read the same file); here it simply means "System".
        return _file.Read(Section, out _) is JsonValue value && value.TryGetValue(out string? name) &&
               Enum.TryParse(name, ignoreCase: true, out AppTheme theme) && Enum.IsDefined(theme)
            ? theme
            : AppTheme.System;
    }

    private void Save()
    {
        try
        {
            // The theme's NAME, not its number: the file stays readable and survives reordering the enum.
            _file.Write(Section, JsonValue.Create(Current.ToString()));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warning("The theme could not be saved", ex);
        }
    }
}
