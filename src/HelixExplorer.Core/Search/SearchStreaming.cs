using HelixExplorer.Core.Localization;
using HelixExplorer.Core.Models;

namespace HelixExplorer.Core.Search;

public readonly record struct SearchMatchHighlight(int Start, int Length);

public sealed record ContentMatchSnippet(string Text, int LineNumber);

public sealed record SearchMatchContext(
    string? ContentSnippet,
    int? LineNumber,
    IReadOnlyList<SearchMatchHighlight> NameHighlights,
    string? ParentDirectory)
{
    public static readonly SearchMatchContext Empty = new(null, null, [], null);

    public string FormattedSnippet => string.IsNullOrEmpty(ContentSnippet)
        ? string.Empty
        : LineNumber is > 0
            ? DomainStrings.Format("Line", LineNumber, ContentSnippet)
            : ContentSnippet;
}

public sealed record SearchMatchItem(
    FileSystemEntry Entry,
    SearchMatchContext Context);

public sealed record SearchBatch(
    IReadOnlyList<SearchMatchItem> Items,
    int ScannedCount,
    int UnreadableCount,
    bool Capped,
    bool IsFinal);

public static class SearchMatchHighlighter
{
    public static IReadOnlyList<SearchMatchHighlight> FindNameHighlights(string name, ParsedSearchQuery query)
    {
        if (string.IsNullOrEmpty(name) || query.IsEmpty)
            return [];

        var needles = new List<string>(query.Phrases.Count + query.Terms.Count);
        needles.AddRange(query.Phrases);
        needles.AddRange(query.Terms);
        if (needles.Count == 0)
            return [];

        var spans = new List<SearchMatchHighlight>();
        foreach (var needle in needles)
        {
            if (string.IsNullOrEmpty(needle))
                continue;

            var idx = name.IndexOf(needle, StringComparison.OrdinalIgnoreCase);
            if (idx >= 0)
                spans.Add(new SearchMatchHighlight(idx, needle.Length));
        }

        if (spans.Count <= 1)
            return spans;

        spans.Sort((a, b) => a.Start != b.Start ? a.Start.CompareTo(b.Start) : b.Length.CompareTo(a.Length));
        var merged = new List<SearchMatchHighlight>(spans.Count) { spans[0] };
        for (var i = 1; i < spans.Count; i++)
        {
            var prev = merged[^1];
            var cur = spans[i];
            if (cur.Start <= prev.Start + prev.Length)
            {
                var end = Math.Max(prev.Start + prev.Length, cur.Start + cur.Length);
                merged[^1] = new SearchMatchHighlight(prev.Start, end - prev.Start);
            }
            else
            {
                merged.Add(cur);
            }
        }

        return merged;
    }

    public static (string Before, string Match, string After) SplitFirstHighlight(
        string displayName,
        IReadOnlyList<SearchMatchHighlight> highlights)
    {
        if (string.IsNullOrEmpty(displayName) || highlights.Count == 0)
            return (displayName, string.Empty, string.Empty);

        var first = highlights[0];
        if (first.Start < 0 || first.Length <= 0 || first.Start >= displayName.Length)
            return (displayName, string.Empty, string.Empty);

        var len = Math.Min(first.Length, displayName.Length - first.Start);
        return (
            displayName[..first.Start],
            displayName.Substring(first.Start, len),
            displayName[(first.Start + len)..]);
    }
}
