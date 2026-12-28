using System.Collections;
using System.Globalization;
using System.Resources;
using System.Text;
using System.Text.RegularExpressions;
using HelixExplorer.Core.Localization;
using HelixExplorer.Localization;

namespace HelixExplorer.ViewModels.Tests.Localization;

public sealed class UiLanguageTests
{
    [Theory]
    [InlineData("fr")]
    [InlineData("es")]
    [InlineData("zh-Hans")]
    [InlineData("ru")]
    public void Choices_shouldProvideCompleteCataloguesWithMatchingPlaceholders(string cultureName)
    {
        var language = UiLanguage.Choices.Single(choice => choice.CultureName == cultureName);
        var culture = CultureInfo.GetCultureInfo(language.CultureName!);

        var uiDifferences = FindDifferences(typeof(UiStrings), culture);
        var coreDifferences = FindDifferences(typeof(DomainStrings), culture);

        uiDifferences.Must().Be(string.Empty);
        coreDifferences.Must().Be(string.Empty);
    }

    private static string FindDifferences(Type owner, CultureInfo culture)
    {
        var manager = new ResourceManager($"{owner.Namespace}.Messages", owner.Assembly);
        var original = manager.GetResourceSet(CultureInfo.InvariantCulture, true, false)!;
        // Parent fallback would conceal missing satellite assemblies and untranslated keys.
        var translated = manager.GetResourceSet(culture, true, false)
            ?? throw new MissingSatelliteAssemblyException(culture.Name);
        var missing = original.Cast<DictionaryEntry>().Where(entry =>
            string.IsNullOrWhiteSpace(translated.GetString((string)entry.Key))
            || Placeholders((string)entry.Value!) != Placeholders(translated.GetString((string)entry.Key)!));
        return string.Join(", ", missing.Select(entry => entry.Key));
    }

    private static string Placeholders(string text)
    {
        _ = CompositeFormat.Parse(text);
        return string.Join(",", Regex.Matches(text, @"\{\d+[^}]*\}").Select(match => match.Value).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("not-a-supported-language", null)]
    [InlineData("EN-ng", "en-NG")]
    public void Resolve_shouldSelectAnAvailableLanguage(string? stored, string? expected)
    {
        var selection = UiLanguage.Resolve(stored);

        selection.CultureName.Must().Be(expected);
    }
}
