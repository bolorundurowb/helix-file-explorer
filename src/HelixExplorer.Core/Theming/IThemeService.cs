namespace HelixExplorer.Core.Theming;

public interface IThemeService
{
    ThemeMode CurrentMode { get; }
    void ApplyLayout(LayoutDensity density, int scale);
    void ApplyTheme(ThemeMode mode);
    event Action<ThemeMode>? ThemeChanged;
}
