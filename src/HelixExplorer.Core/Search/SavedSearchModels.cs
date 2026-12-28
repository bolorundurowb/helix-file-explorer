using HelixExplorer.Core.Localization;
namespace HelixExplorer.Core.Search;

/// <summary>
/// Versioned definition of a user-saved search query and its scope, persisted
/// separately from transient search results.
/// </summary>
public sealed record SavedSearchDefinition(
    Guid Id,
    string Name,
    string Query,
    SearchScopeKind Scope,
    IReadOnlyList<string> RootPaths,
    int DefinitionVersion,
    DateTimeOffset CreatedUtc,
    DateTimeOffset UpdatedUtc)
{
    public const int CurrentDefinitionVersion = 1;

    public string ScopeSummary => SavedSearchFormatting.FormatScopeSummary(Scope, RootPaths);
}

/// <summary>
/// One recorded entry in recent search history, stored independently from saved searches.
/// </summary>
public sealed record SearchHistoryEntry(
    Guid Id,
    string Query,
    SearchScopeKind Scope,
    IReadOnlyList<string> RootPaths,
    DateTimeOffset ExecutedUtc)
{
    public string ScopeSummary => SavedSearchFormatting.FormatScopeSummary(Scope, RootPaths);
}

public static class SavedSearchFormatting
{
    public static string FormatScopeSummary(SearchScopeKind scope, IReadOnlyList<string> rootPaths)
    {
        var scopeLabel = scope switch
        {
            SearchScopeKind.CurrentFolder => DomainStrings.Get("CurrentFolder"),
            SearchScopeKind.Subfolders => DomainStrings.Get("Subfolders"),
            SearchScopeKind.SelectedLocations => DomainStrings.Get("SelectedLocations"),
            SearchScopeKind.IndexedSystem => DomainStrings.Get("Indexed"),
            _ => DomainStrings.Get("CurrentFolder"),
        };

        if (rootPaths.Count == 0)
            return scopeLabel;

        if (rootPaths.Count == 1)
        {
            var leaf = GetLeafName(rootPaths[0]);
            return string.IsNullOrEmpty(leaf) ? scopeLabel : $"{scopeLabel} · {leaf}";
        }

        return DomainStrings.Format("Locations", scopeLabel, rootPaths.Count);
    }

    private static string GetLeafName(string path)
    {
        var trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.IsNullOrEmpty(trimmed))
            return path;

        var leaf = Path.GetFileName(trimmed);
        return string.IsNullOrEmpty(leaf) ? trimmed : leaf;
    }
}
