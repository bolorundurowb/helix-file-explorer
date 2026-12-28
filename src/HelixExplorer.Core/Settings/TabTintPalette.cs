using HelixExplorer.Core.Localization;
namespace HelixExplorer.Core.Settings;

public sealed record TabTintOption(string Name, string Hex);

/// <summary>
/// Windows Terminal's tab colour grid, in row-major order. A distinct type from
/// <see cref="FolderColorOption"/> so folder and sidebar menus cannot pick this list up.
/// Names are for screen readers only; the menu shows the swatch.
/// </summary>
public static class TabTintPalette
{
    public static IReadOnlyList<TabTintOption> All { get; } =
    [
        new(DomainStrings.Get("Crimson"), "#DC143C"),
        new(DomainStrings.Get("SteelBlue"), "#4682B4"),
        new(DomainStrings.Get("MediumSeaGreen"), "#3CB371"),
        new(DomainStrings.Get("DarkOrange"), "#FF8C00"),
        new(DomainStrings.Get("MediumVioletRed"), "#C71585"),
        new(DomainStrings.Get("DodgerBlue"), "#1E90FF"),
        new(DomainStrings.Get("LimeGreen"), "#32CD32"),
        new(DomainStrings.Get("Yellow"), "#FFFF00"),
        new(DomainStrings.Get("BlueViolet"), "#8A2BE2"),
        new(DomainStrings.Get("SlateBlue"), "#6A5ACD"),
        new(DomainStrings.Get("Lime"), "#00FF00"),
        new(DomainStrings.Get("Tan"), "#D2B48C"),
        new(DomainStrings.Get("Magenta"), "#FF00FF"),
        new(DomainStrings.Get("Cyan"), "#00FFFF"),
        new(DomainStrings.Get("SkyBlue"), "#87CEEB"),
        new(DomainStrings.Get("DarkGray"), "#A9A9A9"),
    ];
}
