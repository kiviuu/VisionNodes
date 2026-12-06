using VisionNodes.App.Services;

namespace VisionNodes.App.ViewModels;

/// <summary>
/// View > Theme: four radio menu items, one property each.
/// </summary>
/// <remarks>
/// Bound TwoWay like View > Minimap: clicking an item sets its IsChecked to true (the setter switches the theme), the
/// group unchecks the others (their setters get false and do nothing). After every change all four are announced
/// again, so the marks also follow a change made elsewhere.
/// </remarks>
public sealed class ThemeMenuViewModel : ViewModelBase
{
    private readonly ThemeService _themes;

    public ThemeMenuViewModel(ThemeService themes)
    {
        _themes = themes;
        themes.Changed += (_, _) =>
        {
            OnPropertyChanged(nameof(IsSystem));
            OnPropertyChanged(nameof(IsLight));
            OnPropertyChanged(nameof(IsDark));
            OnPropertyChanged(nameof(IsHighContrast));
        };
    }

    public bool IsSystem { get => Is(AppTheme.System); set => Choose(AppTheme.System, value); }

    public bool IsLight { get => Is(AppTheme.Light); set => Choose(AppTheme.Light, value); }

    public bool IsDark { get => Is(AppTheme.Dark); set => Choose(AppTheme.Dark, value); }

    public bool IsHighContrast { get => Is(AppTheme.HighContrast); set => Choose(AppTheme.HighContrast, value); }

    private bool Is(AppTheme theme) => _themes.Current == theme;

    private void Choose(AppTheme theme, bool chosen)
    {
        if (chosen && _themes.Current != theme)
        {
            _themes.Set(theme);
        }
    }
}
