namespace HelixExplorer.Core.Theming;

public interface IThemeService
{
    ThemeMode CurrentMode { get; }
    void ApplyLayout(LayoutDensity density, int scale, bool tint);
    void ApplyTheme(ThemeMode mode);
    event Action<ThemeMode>? ThemeChanged;
}
