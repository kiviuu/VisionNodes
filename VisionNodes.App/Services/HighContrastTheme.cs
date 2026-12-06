using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Styling;

namespace VisionNodes.App.Services;

/// <summary>
/// Builds the High contrast colours from the Dark ones: every brush and colour the themes (Fluent, Nodify, the code
/// editor) define for Dark is translated by its role - background, text, border, accent - into the scheme of the
/// system high-contrast themes: black backgrounds, white text and borders, yellow accent and focus, black on yellow.
/// </summary>
/// <remarks>
/// <para>
/// Why generated and not written out in App.axaml: the Fluent theme gives every control its OWN brushes (about 900 -
/// ButtonBackground, TextControlBorderBrushPointerOver, MenuFlyoutPresenterBackground, ...), each filled from the
/// theme's colour tokens when the theme loads. Overriding only the tokens (TextFillColorPrimaryBrush, ...) therefore
/// changes nothing a control draws - the first version of this theme did exactly that and looked like Dark. A list
/// of the 900 by hand would be long and would break with the next theme update; deriving them keeps up by itself.
/// </para>
/// <para>
/// The role comes from the key's name (Fluent's names are systematic: ...Border..., ...Foreground,
/// ...PointerOver, ...Disabled) and from the Dark colour itself: how bright it looks on the dark background, and
/// whether it is the accent's hue. An entry written in App.axaml's High contrast dictionary wins over a derived one.
/// </para>
/// </remarks>
public static class HighContrastTheme
{
    private static readonly Color Black = Color.FromRgb(0x00, 0x00, 0x00);
    private static readonly Color White = Color.FromRgb(0xFF, 0xFF, 0xFF);
    private static readonly Color Disabled = Color.FromRgb(0xA0, 0xA0, 0xA0);
    private static readonly Color Accent = Color.FromRgb(0xFF, 0xD8, 0x00);
    private static readonly Color AccentPointerOver = Color.FromRgb(0xFF, 0xE3, 0x4D);
    private static readonly Color AccentPressed = Color.FromRgb(0xE6, 0xC2, 0x00);

    // Under white text (a selected row): dark enough for a contrast of about 7:1, still recognisably the accent.
    private static readonly Color AccentDark = Color.FromRgb(0x66, 0x55, 0x00);

    // Backgrounds of a control being hovered / pressed / selected: dark enough for white text, but visibly not black.
    private static readonly Color BackgroundPointerOver = Color.FromRgb(0x33, 0x33, 0x33);
    private static readonly Color BackgroundPressed = Color.FromRgb(0x52, 0x52, 0x52);
    private static readonly Color BackgroundSelected = Color.FromRgb(0x40, 0x40, 0x40);
    private static readonly Color Track = Color.FromRgb(0x7A, 0x7A, 0x7A);

    /// <summary>
    /// Fills the application's High contrast dictionary (once; a second call does nothing). Called when the theme is
    /// chosen, so the other themes pay nothing.
    /// </summary>
    public static void EnsureBuilt(Application app)
    {
        if (!app.Resources.ThemeDictionaries.TryGetValue(ThemeService.HighContrast, out IThemeVariantProvider? provider) ||
            provider is not IResourceDictionary target)
        {
            var created = new ResourceDictionary();
            app.Resources.ThemeDictionaries[ThemeService.HighContrast] = created;
            target = created;
        }
        if (target.ContainsKey(BuiltMarker))
        {
            return;
        }

        // Later sources win, as in Avalonia's own lookup (a later style overrides an earlier one).
        var dark = new Dictionary<object, object?>();
        foreach (IResourceDictionary dictionary in app.Styles.SelectMany(DarkDictionaries))
        {
            foreach (object key in dictionary.Keys.ToList())
            {
                // TryGetResource, not the indexer: the values are stored "deferred" (built on first use). Building one
                // out of its usual place can fail - e.g. a {StaticResource} it names lives elsewhere (seen with
                // Fluent's ToolTip resources); such an entry is skipped and simply stays as in Dark.
                try
                {
                    if (dictionary.TryGetResource(key, ThemeVariant.Dark, out object? value))
                    {
                        dark[key] = value;
                    }
                }
                catch (KeyNotFoundException)
                {
                }
            }
        }

        Color? accent = AccentOf(dark);
        foreach ((object key, object? value) in dark)
        {
            if (target.ContainsKey(key) || key is not string name)
            {
                continue;
            }
            object? translated = value switch
            {
                Color color => Translate(name, color, accent),
                ISolidColorBrush brush => new SolidColorBrush(Translate(name, brush.Color, accent), brush.Opacity),
                IGradientBrush gradient => Translate(name, gradient, accent),
                _ => null
            };
            if (translated is not null)
            {
                target[key] = translated;
            }
        }
        target[BuiltMarker] = true;
    }

    /// <summary>Marks the dictionary as filled; an object key, so it can never clash with a resource name.</summary>
    private static readonly object BuiltMarker = new();

    /// <summary>The Dark dictionaries of a style and everything it includes or merges.</summary>
    private static IEnumerable<IResourceDictionary> DarkDictionaries(IStyle style) => style switch
    {
        StyleInclude include => include.Loaded is { } loaded ? DarkDictionaries(loaded) : [],
        Styles styles => DarkDictionaries(styles.Resources).Concat(styles.SelectMany(DarkDictionaries)),
        StyleBase single => DarkDictionaries(single.Resources),
        _ => []
    };

    private static IEnumerable<IResourceDictionary> DarkDictionaries(IResourceDictionary dictionary)
    {
        foreach (IResourceProvider merged in dictionary.MergedDictionaries)
        {
            if (merged is IResourceDictionary inner)
            {
                foreach (IResourceDictionary found in DarkDictionaries(inner))
                {
                    yield return found;
                }
            }
        }
        if (dictionary.ThemeDictionaries.TryGetValue(ThemeVariant.Dark, out IThemeVariantProvider? dark) &&
            dark is IResourceDictionary darkDictionary)
        {
            yield return darkDictionary;
        }
    }

    /// <summary>Dark's accent colour (the system's accent, lightened for dark backgrounds), to recognise its hue.</summary>
    private static Color? AccentOf(Dictionary<object, object?> dark) =>
        dark.GetValueOrDefault("AccentFillColorDefaultBrush") is ISolidColorBrush brush ? brush.Color :
        dark.GetValueOrDefault("SystemAccentColorLight2") is Color color ? color : null;

    private static IBrush Translate(string name, IGradientBrush gradient, Color? accent)
    {
        // Fluent's "elevation" borders are gradients (lighter at the top); in high contrast a border is one solid line.
        if (IsBorder(name))
        {
            return new SolidColorBrush(Translate(name, gradient.GradientStops.FirstOrDefault()?.Color ?? White, accent));
        }
        var stops = new GradientStops();
        stops.AddRange(gradient.GradientStops.Select(s => new GradientStop(Translate(name, s.Color, accent), s.Offset)));
        return gradient switch
        {
            LinearGradientBrush linear => new LinearGradientBrush
            {
                StartPoint = linear.StartPoint, EndPoint = linear.EndPoint, GradientStops = stops, Opacity = linear.Opacity
            },
            _ => new SolidColorBrush(stops.FirstOrDefault()?.Color ?? Black)
        };
    }

    /// <summary>One colour of Dark -> High contrast, by the key's role and by how the colour looks on dark.</summary>
    internal static Color Translate(string name, Color dark, Color? accent)
    {
        // Invisible stays invisible (hidden borders, transparent "subtle" button backgrounds).
        if (dark.A == 0)
        {
            return dark;
        }
        if (name.StartsWith("FocusStroke", StringComparison.Ordinal))
        {
            return name.Contains("Inner", StringComparison.Ordinal) ? Black : Accent;
        }
        // Meanings (error, warning, success): keep their colour - it already stands out on dark, and red must stay
        // red even when the system's accent happens to be red too.
        if (IsStatus(name))
        {
            return dark;
        }

        bool disabled = name.Contains("Disabled", StringComparison.Ordinal);
        double brightness = Brightness(dark);
        bool accentHue = accent is { } a && SameHue(dark, a);

        // The accent. Its light shades (filled buttons, check boxes, links, focus lines) turn yellow - Dark already
        // puts dark text on them. Its dark shades sit under WHITE text in Dark (a selected list row), so they turn a
        // dark yellow that white stays readable on. A dark colour named "Accent" is what is drawn ON the accent: black.
        if (accentHue || name.Contains("Accent", StringComparison.Ordinal) || name.Contains("Hyperlink", StringComparison.Ordinal))
        {
            if (disabled)
            {
                return brightness < 0.25 ? Black : Disabled;
            }
            if (accentHue && brightness < 0.5)
            {
                return AccentDark;
            }
            return accentHue || brightness >= 0.35
                ? ByState(name, Accent, AccentPointerOver, AccentPressed, Accent)
                : Black;
        }
        // Borders before anything else: in high contrast every visible edge is a solid line, even one Dark draws
        // as a faint black shadow line (menus, flyouts).
        if (IsBorder(name))
        {
            return disabled ? Disabled : White;
        }
        // Shadows and dimming layers (black, see-through): keep them, they are not part of the contrast.
        if (dark is { R: < 0x10, G: < 0x10, B: < 0x10 } && dark.A < 0xFF)
        {
            return dark;
        }
        // The track of a progress bar / slider: its filled part is yellow, which hardly shows on white.
        if (name.StartsWith("ProgressBarBackground", StringComparison.Ordinal) ||
            name.StartsWith("SliderTrackFill", StringComparison.Ordinal))
        {
            return disabled ? Black : Track;
        }
        // Text, glyphs, strong strokes: light in Dark -> white; the half-bright ones (disabled text) -> grey.
        if (brightness >= 0.45)
        {
            return disabled ? Disabled : White;
        }
        if (brightness >= 0.25)
        {
            return Disabled;
        }
        // Dark text or a glyph = drawn on a light surface (a check mark on the checked box): black, not a grey.
        if (name.Contains("Foreground", StringComparison.Ordinal) || name.Contains("Glyph", StringComparison.Ordinal))
        {
            return Black;
        }
        // Backgrounds: black, with a visible grey while hovered, pressed or selected.
        return ByState(name, Black, BackgroundPointerOver, BackgroundPressed, BackgroundSelected);
    }

    private static bool IsStatus(string name) =>
        name.Contains("Critical", StringComparison.Ordinal) || name.Contains("Caution", StringComparison.Ordinal) ||
        name.Contains("Success", StringComparison.Ordinal) || name.Contains("Attention", StringComparison.Ordinal) ||
        name.Contains("Error", StringComparison.Ordinal) || name.Contains("Warning", StringComparison.Ordinal);

    private static bool IsBorder(string name) =>
        name.Contains("Border", StringComparison.Ordinal) || name.Contains("Stroke", StringComparison.Ordinal) ||
        name.Contains("Separator", StringComparison.Ordinal) || name.Contains("Divider", StringComparison.Ordinal);

    private static Color ByState(string name, Color normal, Color pointerOver, Color pressed, Color selected) =>
        name.Contains("Pressed", StringComparison.Ordinal) ? pressed :
        name.Contains("PointerOver", StringComparison.Ordinal) ? pointerOver :
        name.Contains("Selected", StringComparison.Ordinal) || name.Contains("Checked", StringComparison.Ordinal) ? selected :
        normal;

    /// <summary>How bright the colour LOOKS over Dark's (near-black) background: alpha counts, 0 = black, 1 = white.</summary>
    private static double Brightness(Color c) => (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255.0 * (c.A / 255.0);

    /// <summary>
    /// A coloured (not grey) colour within 25 degrees of the accent's hue. The bar is low on purpose: Dark uses the
    /// accent's LIGHT shades, which are pastel (saturation around 0.2) - a red accent becomes a pale pink there.
    /// </summary>
    private static bool SameHue(Color c, Color accent)
    {
        HsvColor hsv = c.ToHsv();
        HsvColor reference = accent.ToHsv();
        if (hsv.S < 0.15 || reference.S < 0.15 || hsv.V < 0.3)
        {
            return false;
        }
        double difference = Math.Abs(hsv.H - reference.H);
        return Math.Min(difference, 360 - difference) <= 25;
    }
}
