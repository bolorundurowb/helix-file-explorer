using System.Globalization;

namespace HelixExplorer.Localization;

public sealed record UiLanguage(string? CultureName)
{
    public static IReadOnlyList<UiLanguage> Choices { get; } =
    [
        new(CultureName: null),
        new("en-NG"),
        new("fr"),
        new("es"),
        new("zh-Hans"),
        new("ru")
    ];

    public string Label => CultureName is null
        ? UiStrings.SystemDefault
        : CultureInfo.GetCultureInfo(CultureName).NativeName;

    internal static UiLanguage Resolve(string? name) =>
        Choices.FirstOrDefault(choice => string.Equals(choice.CultureName, name, StringComparison.OrdinalIgnoreCase))
        ?? Choices[0];

    internal static void Apply(string? name)
    {
        if (Resolve(name).CultureName is not { } selected)
            return;

        var culture = CultureInfo.GetCultureInfo(selected);
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        CultureInfo.CurrentUICulture = culture;
    }
}
