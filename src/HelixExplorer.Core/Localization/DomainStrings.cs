using System.Globalization;
using System.Resources;

namespace HelixExplorer.Core.Localization;

public static class DomainStrings
{
    private static readonly ResourceManager Resources = new("HelixExplorer.Core.Localization.Messages", typeof(DomainStrings).Assembly);

    public static string Get(string key) => Resources.GetString(key, CultureInfo.CurrentUICulture)
        ?? throw new MissingManifestResourceException($"Missing resource {key}.");

    public static string Format(string key, params ReadOnlySpan<object?> values) =>
        string.Format(CultureInfo.CurrentCulture, Get(key), values);
}
