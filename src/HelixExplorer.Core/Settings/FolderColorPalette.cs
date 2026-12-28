using HelixExplorer.Core.Localization;
namespace HelixExplorer.Core.Settings;

public sealed record FolderColorOption(string Name, string Hex);

/// <summary>
/// The colour list offered for folders and sidebar items, so those menus cannot drift apart.
/// Tab colours use <see cref="TabTintPalette"/>.
/// </summary>
public static class FolderColorPalette
{
    public static IReadOnlyList<FolderColorOption> All { get; } =
    [
        new(DomainStrings.Get("Red"), "#E81123"),
        new(DomainStrings.Get("Orange"), "#F7630C"),
        new(DomainStrings.Get("Green"), "#107C10"),
        new(DomainStrings.Get("Blue"), "#0078D4"),
        new(DomainStrings.Get("Purple"), "#8764B8"),
        new(DomainStrings.Get("Teal"), "#00B294"),
        new(DomainStrings.Get("Pink"), "#E3008C"),
    ];
}
