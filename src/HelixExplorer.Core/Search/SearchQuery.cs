using HelixExplorer.Core.Localization;
using System.Globalization;
using System.Text;
using HelixExplorer.Core.Filtering;
using HelixExplorer.Core.Models;

namespace HelixExplorer.Core.Search;

public enum SearchScopeKind
{
    CurrentFolder,
    Subfolders,
    SelectedLocations,
    IndexedSystem,
}

public enum SearchFilterChipKind
{
    Phrase,
    Glob,
    Type,
    Extension,
    Size,
    Modified,
    Exclude,
    Content,
}

public sealed record SearchFilterChip(
    string Id,
    SearchFilterChipKind Kind,
    string Key,
    string Value,
    string DisplayLabel,
    string RawToken,
    int StartIndex,
    int Length);

public sealed record SearchQueryDiagnostic(string Message, int Position, int Length);

public enum SearchEntryTypeFilter
{
    Any,
    File,
    Folder,
    Image,
    Video,
    Audio,
    Document,
    Archive,
    Code,
}

public readonly record struct SizeRangeFilter(long? MinBytes, long? MaxBytes)
{
    public bool Matches(long bytes)
        => (!MinBytes.HasValue || bytes >= MinBytes.Value)
           && (!MaxBytes.HasValue || bytes <= MaxBytes.Value);
}

public readonly record struct DateRangeFilter(DateTime? MinUtc, DateTime? MaxUtc)
{
    public bool Matches(DateTime utc)
        => (!MinUtc.HasValue || utc >= MinUtc.Value)
           && (!MaxUtc.HasValue || utc <= MaxUtc.Value);
}

/// <summary>
/// Unified search and filter query model shared by current-folder filtering (<c>Ctrl+F</c>) and
/// recursive/multi-location search (<c>Ctrl+Shift+F</c>).
/// </summary>
public sealed class ParsedSearchQuery
{
    public static readonly ParsedSearchQuery Empty = new(
        string.Empty,
        [],
        [],
        [],
        [],
        SearchEntryTypeFilter.Any,
        [],
        [],
        [],
        [],
        [],
        [],
        []);

    public ParsedSearchQuery(
        string rawQuery,
        IReadOnlyList<string> terms,
        IReadOnlyList<string> phrases,
        IReadOnlyList<string> globs,
        IReadOnlyList<string> exclusions,
        SearchEntryTypeFilter typeFilter,
        IReadOnlyList<string> extensions,
        IReadOnlyList<string> excludedExtensions,
        IReadOnlyList<SizeRangeFilter> sizeFilters,
        IReadOnlyList<DateRangeFilter> modifiedFilters,
        IReadOnlyList<string> contentTerms,
        IReadOnlyList<SearchFilterChip> chips,
        IReadOnlyList<SearchQueryDiagnostic> diagnostics)
    {
        RawQuery = rawQuery;
        Terms = terms;
        Phrases = phrases;
        Globs = globs;
        Exclusions = exclusions;
        TypeFilter = typeFilter;
        Extensions = extensions;
        ExcludedExtensions = excludedExtensions;
        SizeFilters = sizeFilters;
        ModifiedFilters = modifiedFilters;
        ContentTerms = contentTerms;
        Chips = chips;
        Diagnostics = diagnostics;
    }

    public string RawQuery { get; }
    public IReadOnlyList<string> Terms { get; }
    public IReadOnlyList<string> Phrases { get; }
    public IReadOnlyList<string> Globs { get; }
    public IReadOnlyList<string> Exclusions { get; }
    public SearchEntryTypeFilter TypeFilter { get; }
    public IReadOnlyList<string> Extensions { get; }
    public IReadOnlyList<string> ExcludedExtensions { get; }
    public IReadOnlyList<SizeRangeFilter> SizeFilters { get; }
    public IReadOnlyList<DateRangeFilter> ModifiedFilters { get; }
    public IReadOnlyList<string> ContentTerms { get; }
    public IReadOnlyList<SearchFilterChip> Chips { get; }
    public IReadOnlyList<SearchQueryDiagnostic> Diagnostics { get; }

    public bool IsEmpty =>
        Terms.Count == 0
        && Phrases.Count == 0
        && Globs.Count == 0
        && Exclusions.Count == 0
        && TypeFilter == SearchEntryTypeFilter.Any
        && Extensions.Count == 0
        && ExcludedExtensions.Count == 0
        && SizeFilters.Count == 0
        && ModifiedFilters.Count == 0
        && ContentTerms.Count == 0;

    public bool HasErrors => Diagnostics.Count > 0;

    public bool HasNamePredicates => Terms.Count > 0 || Phrases.Count > 0 || Globs.Count > 0;

    public bool HasStructuredFilters =>
        TypeFilter != SearchEntryTypeFilter.Any
        || Extensions.Count > 0
        || ExcludedExtensions.Count > 0
        || SizeFilters.Count > 0
        || ModifiedFilters.Count > 0
        || Exclusions.Count > 0
        || ContentTerms.Count > 0
        || Phrases.Count > 0;

    public string FirstErrorMessage => Diagnostics.Count > 0 ? Diagnostics[0].Message : string.Empty;
}

public static class SearchQueryParser
{
    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp", ".svg", ".ico", ".tif", ".tiff", ".heic", ".avif" };

    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".mp4", ".mkv", ".mov", ".avi", ".webm", ".wmv", ".m4v" };

    private static readonly HashSet<string> AudioExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".mp3", ".wav", ".flac", ".aac", ".ogg", ".m4a", ".wma", ".opus" };

    private static readonly HashSet<string> DocumentExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".txt", ".md", ".rtf", ".odt", ".csv", ".docm", ".pptm", ".xlsm", ".epub" };

    private static readonly HashSet<string> ArchiveExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".zip", ".7z", ".rar", ".tar", ".gz", ".tgz", ".bz2", ".xz" };

    private static readonly HashSet<string> CodeExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".cs", ".fs", ".vb", ".ts", ".tsx", ".js", ".jsx", ".py", ".rs", ".go", ".java", ".kt", ".c", ".cpp", ".h", ".hpp", ".json", ".xml", ".yaml", ".yml", ".toml", ".axaml", ".xaml", ".html", ".css", ".sql", ".ps1", ".sh" };

    public static ParsedSearchQuery Parse(string? rawQuery, DateTime? utcNow = null)
    {
        if (string.IsNullOrWhiteSpace(rawQuery))
            return ParsedSearchQuery.Empty;

        var now = (utcNow ?? DateTime.UtcNow).ToUniversalTime();
        var terms = new List<string>();
        var phrases = new List<string>();
        var globs = new List<string>();
        var exclusions = new List<string>();
        var typeFilter = SearchEntryTypeFilter.Any;
        var extensions = new List<string>();
        var excludedExtensions = new List<string>();
        var sizeFilters = new List<SizeRangeFilter>();
        var modifiedFilters = new List<DateRangeFilter>();
        var contentTerms = new List<string>();
        var chips = new List<SearchFilterChip>();
        var diagnostics = new List<SearchQueryDiagnostic>();

        var tokens = Tokenize(rawQuery, diagnostics);
        var chipIndex = 0;

        foreach (var token in tokens)
        {
            var raw = token.Raw;
            var negated = false;
            var body = token.Value;

            if (raw.StartsWith('-') && raw.Length > 1 && !token.WasLeadingQuote)
            {
                negated = true;
                body = body.StartsWith('-') ? body[1..] : body;
            }

            if (string.IsNullOrWhiteSpace(body))
                continue;

            var colonIndex = token.WasLeadingQuote ? -1 : body.IndexOf(':');
            if (colonIndex > 0)
            {
                var key = body[..colonIndex].ToLowerInvariant();
                var val = Unquote(body[(colonIndex + 1)..]);

                if (string.IsNullOrWhiteSpace(val))
                {
                    diagnostics.Add(new SearchQueryDiagnostic(
                        DomainStrings.Format("FilterNeedsAValueForExamplePdf", key, key),
                        token.Start,
                        token.Length));
                    continue;
                }

                switch (key)
                {
                    case "type":
                        if (TryParseType(val, out var parsedType))
                        {
                            typeFilter = parsedType;
                            chips.Add(new SearchFilterChip(
                                $"chip-{chipIndex++}",
                                SearchFilterChipKind.Type,
                                "type",
                                val.ToLowerInvariant(),
                                DomainStrings.Format("Type", val.ToLowerInvariant()),
                                raw,
                                token.Start,
                                token.Length));
                        }
                        else
                        {
                            diagnostics.Add(new SearchQueryDiagnostic(
                                DomainStrings.Format("UnknownTypeTryFileFolderImageVideoAudio", val),
                                token.Start,
                                token.Length));
                        }

                        continue;

                    case "ext":
                        var parts = val.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                        if (parts.Length == 0)
                        {
                            diagnostics.Add(new SearchQueryDiagnostic(
                                DomainStrings.Get("FilterExtNeedsAnExtensionForExampleExt"),
                                token.Start,
                                token.Length));
                            continue;
                        }

                        foreach (var part in parts)
                        {
                            var normalized = part.StartsWith('.') ? part : "." + part;
                            if (negated)
                                excludedExtensions.Add(normalized);
                            else
                                extensions.Add(normalized);
                        }

                        chips.Add(new SearchFilterChip(
                            $"chip-{chipIndex++}",
                            negated ? SearchFilterChipKind.Exclude : SearchFilterChipKind.Extension,
                            negated ? "-ext" : "ext",
                            val,
                            negated ? DomainStrings.Format("ExcludeExt", val) : DomainStrings.Format("Ext", val),
                            raw,
                            token.Start,
                            token.Length));
                        continue;

                    case "size":
                        if (TryParseSizeRange(val, out var sizeRange))
                        {
                            sizeFilters.Add(sizeRange);
                            chips.Add(new SearchFilterChip(
                                $"chip-{chipIndex++}",
                                SearchFilterChipKind.Size,
                                "size",
                                val,
                                DomainStrings.Format("Size2", val),
                                raw,
                                token.Start,
                                token.Length));
                        }
                        else
                        {
                            diagnostics.Add(new SearchQueryDiagnostic(
                                DomainStrings.Format("InvalidSizeFilterTryEGSize5mb", raw),
                                token.Start,
                                token.Length));
                        }

                        continue;

                    case "modified" or "date":
                        if (TryParseDateRange(val, now, out var dateRange))
                        {
                            modifiedFilters.Add(dateRange);
                            chips.Add(new SearchFilterChip(
                                $"chip-{chipIndex++}",
                                SearchFilterChipKind.Modified,
                                key,
                                val,
                                DomainStrings.Format("Modified", val),
                                raw,
                                token.Start,
                                token.Length));
                        }
                        else
                        {
                            diagnostics.Add(new SearchQueryDiagnostic(
                                DomainStrings.Format("InvalidDateFilterTryTodayYesterdayWeekMonth", raw),
                                token.Start,
                                token.Length));
                        }

                        continue;

                    case "content" or "text":
                        contentTerms.Add(val);
                        chips.Add(new SearchFilterChip(
                            $"chip-{chipIndex++}",
                            SearchFilterChipKind.Content,
                            "content",
                            val,
                            DomainStrings.Format("Content", val),
                            raw,
                            token.Start,
                            token.Length));
                        continue;
                }
            }

            if (negated)
            {
                var excluded = Unquote(body);
                exclusions.Add(excluded);
                chips.Add(new SearchFilterChip(
                    $"chip-{chipIndex++}",
                    SearchFilterChipKind.Exclude,
                    "-",
                    excluded,
                    DomainStrings.Format("Exclude", excluded),
                    raw,
                    token.Start,
                    token.Length));
                continue;
            }

            if (token.WasLeadingQuote)
            {
                var phrase = Unquote(body);
                if (!string.IsNullOrEmpty(phrase))
                {
                    phrases.Add(phrase);
                    chips.Add(new SearchFilterChip(
                        $"chip-{chipIndex++}",
                        SearchFilterChipKind.Phrase,
                        "phrase",
                        phrase,
                        $"\"{phrase}\"",
                        raw,
                        token.Start,
                        token.Length));
                }

                continue;
            }

            if (GlobMatcher.HasGlobMetacharacters(body))
            {
                globs.Add(body);
                chips.Add(new SearchFilterChip(
                    $"chip-{chipIndex++}",
                    SearchFilterChipKind.Glob,
                    "glob",
                    body,
                    DomainStrings.Format("Pattern", body),
                    raw,
                    token.Start,
                    token.Length));
                continue;
            }

            terms.Add(body);
        }

        return new ParsedSearchQuery(
            rawQuery,
            terms,
            phrases,
            globs,
            exclusions,
            typeFilter,
            extensions,
            excludedExtensions,
            sizeFilters,
            modifiedFilters,
            contentTerms,
            chips,
            diagnostics);
    }

    public static string RemoveChip(string rawQuery, SearchFilterChip chip)
    {
        if (string.IsNullOrEmpty(rawQuery) || chip is null)
            return rawQuery ?? string.Empty;

        if (chip.StartIndex < 0 || chip.StartIndex + chip.Length > rawQuery.Length)
            return rawQuery;

        var before = rawQuery[..chip.StartIndex].TrimEnd();
        var after = rawQuery[(chip.StartIndex + chip.Length)..].TrimStart();
        if (string.IsNullOrEmpty(before))
            return after;
        if (string.IsNullOrEmpty(after))
            return before;
        return $"{before} {after}";
    }

    public static string AppendFilterToken(string? rawQuery, string token)
    {
        var trimmed = rawQuery?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(trimmed))
            return token;
        return $"{trimmed} {token}";
    }

    public static bool MatchesTypeCategory(in FileSystemEntry entry, SearchEntryTypeFilter typeFilter)
    {
        return typeFilter switch
        {
            SearchEntryTypeFilter.Any => true,
            SearchEntryTypeFilter.Folder => entry.IsDirectory,
            SearchEntryTypeFilter.File => !entry.IsDirectory,
            SearchEntryTypeFilter.Image => !entry.IsDirectory && ImageExtensions.Contains(entry.Extension),
            SearchEntryTypeFilter.Video => !entry.IsDirectory && VideoExtensions.Contains(entry.Extension),
            SearchEntryTypeFilter.Audio => !entry.IsDirectory && AudioExtensions.Contains(entry.Extension),
            SearchEntryTypeFilter.Document => !entry.IsDirectory && DocumentExtensions.Contains(entry.Extension),
            SearchEntryTypeFilter.Archive => !entry.IsDirectory && ArchiveExtensions.Contains(entry.Extension),
            SearchEntryTypeFilter.Code => !entry.IsDirectory && CodeExtensions.Contains(entry.Extension),
            _ => true,
        };
    }

    private readonly record struct RawToken(string Raw, string Value, int Start, int Length, bool WasLeadingQuote);

    private static List<RawToken> Tokenize(string input, List<SearchQueryDiagnostic> diagnostics)
    {
        var result = new List<RawToken>();
        var i = 0;
        var n = input.Length;

        while (i < n)
        {
            while (i < n && char.IsWhiteSpace(input[i]))
                i++;
            if (i >= n)
                break;

            var start = i;
            var wasLeadingQuote = input[i] == '"';
            var sb = new StringBuilder();
            var inQuotes = false;

            while (i < n)
            {
                var c = input[i];
                if (c == '"')
                {
                    inQuotes = !inQuotes;
                    sb.Append(c);
                    i++;
                    continue;
                }

                if (!inQuotes && char.IsWhiteSpace(c))
                    break;

                sb.Append(c);
                i++;
            }

            if (inQuotes)
            {
                diagnostics.Add(new SearchQueryDiagnostic(
                    DomainStrings.Format("UnterminatedQuoteStartingAtPosition", start + 1),
                    start,
                    i - start));
            }

            var raw = input[start..i];
            result.Add(new RawToken(raw, sb.ToString(), start, i - start, wasLeadingQuote));
        }

        return result;
    }

    private static string Unquote(string value)
    {
        var trimmed = value.Trim();
        if (trimmed.Length >= 2 && trimmed[0] == '"' && trimmed[^1] == '"')
            return trimmed[1..^1];
        if (trimmed.StartsWith('"'))
            return trimmed[1..];
        if (trimmed.EndsWith('"'))
            return trimmed[..^1];
        return trimmed;
    }

    private static bool TryParseType(string value, out SearchEntryTypeFilter filter)
    {
        filter = value.ToLowerInvariant() switch
        {
            "file" or "files" => SearchEntryTypeFilter.File,
            "folder" or "folders" or "dir" or "directory" => SearchEntryTypeFilter.Folder,
            "image" or "images" or "img" or "photo" => SearchEntryTypeFilter.Image,
            "video" or "videos" => SearchEntryTypeFilter.Video,
            "audio" or "music" => SearchEntryTypeFilter.Audio,
            "document" or "documents" or "doc" or "docs" => SearchEntryTypeFilter.Document,
            "archive" or "archives" or "zip" => SearchEntryTypeFilter.Archive,
            "code" or "source" => SearchEntryTypeFilter.Code,
            _ => SearchEntryTypeFilter.Any,
        };
        return filter != SearchEntryTypeFilter.Any;
    }

    private static bool TryParseSizeRange(string value, out SizeRangeFilter range)
    {
        range = default;
        var v = value.Trim();
        var dots = v.IndexOf("..", StringComparison.Ordinal);
        if (dots >= 0)
        {
            var left = v[..dots].Trim();
            var right = v[(dots + 2)..].Trim();
            long? min = null;
            long? max = null;
            if (!string.IsNullOrEmpty(left))
            {
                if (!TryParseByteSize(left, out var parsedMin))
                    return false;
                min = parsedMin;
            }

            if (!string.IsNullOrEmpty(right))
            {
                if (!TryParseByteSize(right, out var parsedMax))
                    return false;
                max = parsedMax;
            }

            if (!min.HasValue && !max.HasValue)
                return false;

            range = new SizeRangeFilter(min, max);
            return true;
        }

        if (v.StartsWith(">=", StringComparison.Ordinal))
        {
            if (!TryParseByteSize(v[2..], out var bytes))
                return false;
            range = new SizeRangeFilter(bytes, null);
            return true;
        }

        if (v.StartsWith("<=", StringComparison.Ordinal))
        {
            if (!TryParseByteSize(v[2..], out var bytes))
                return false;
            range = new SizeRangeFilter(null, bytes);
            return true;
        }

        if (v.StartsWith('>'))
        {
            if (!TryParseByteSize(v[1..], out var bytes))
                return false;
            range = new SizeRangeFilter(bytes + 1, null);
            return true;
        }

        if (v.StartsWith('<'))
        {
            if (!TryParseByteSize(v[1..], out var bytes))
                return false;
            range = new SizeRangeFilter(null, Math.Max(0, bytes - 1));
            return true;
        }

        if (!TryParseByteSize(v, out var exact))
            return false;

        range = new SizeRangeFilter(exact, exact);
        return true;
    }

    private static bool TryParseByteSize(string raw, out long bytes)
    {
        bytes = 0;
        var s = raw.Trim();
        if (s.Length == 0)
            return false;

        var idx = 0;
        while (idx < s.Length && (char.IsDigit(s[idx]) || s[idx] == '.'))
            idx++;

        if (idx == 0)
            return false;

        if (!double.TryParse(s[..idx], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number)
            || number < 0)
        {
            return false;
        }

        var unit = s[idx..].Trim().ToLowerInvariant();
        var multiplier = unit switch
        {
            "" or "b" => 1.0,
            "k" or "kb" or "kib" => 1024.0,
            "m" or "mb" or "mib" => 1024.0 * 1024.0,
            "g" or "gb" or "gib" => 1024.0 * 1024.0 * 1024.0,
            "t" or "tb" or "tib" => 1024.0 * 1024.0 * 1024.0 * 1024.0,
            _ => -1.0,
        };

        if (multiplier < 0)
            return false;

        bytes = (long)Math.Round(number * multiplier);
        return true;
    }

    private static bool TryParseDateRange(string value, DateTime utcNow, out DateRangeFilter range)
    {
        range = default;
        var v = value.Trim().ToLowerInvariant();
        var todayStart = utcNow.Date;

        switch (v)
        {
            case "today":
                range = new DateRangeFilter(todayStart, null);
                return true;
            case "yesterday":
                range = new DateRangeFilter(todayStart.AddDays(-1), todayStart);
                return true;
            case "week" or "7d" or "thisweek":
                range = new DateRangeFilter(utcNow.AddDays(-7), null);
                return true;
            case "month" or "30d" or "thismonth":
                range = new DateRangeFilter(utcNow.AddDays(-30), null);
                return true;
            case "year" or "365d" or "thisyear":
                range = new DateRangeFilter(utcNow.AddDays(-365), null);
                return true;
        }

        var dots = v.IndexOf("..", StringComparison.Ordinal);
        if (dots >= 0)
        {
            var left = v[..dots].Trim();
            var right = v[(dots + 2)..].Trim();
            DateTime? min = null;
            DateTime? max = null;
            if (!string.IsNullOrEmpty(left))
            {
                if (!TryParseIsoDate(left, out var parsedMin))
                    return false;
                min = parsedMin;
            }

            if (!string.IsNullOrEmpty(right))
            {
                if (!TryParseIsoDate(right, out var parsedMax))
                    return false;
                max = parsedMax.AddDays(1);
            }

            if (!min.HasValue && !max.HasValue)
                return false;

            range = new DateRangeFilter(min, max);
            return true;
        }

        if (v.StartsWith(">=", StringComparison.Ordinal))
        {
            if (!TryParseIsoDate(v[2..], out var dt))
                return false;
            range = new DateRangeFilter(dt, null);
            return true;
        }

        if (v.StartsWith("<=", StringComparison.Ordinal))
        {
            if (!TryParseIsoDate(v[2..], out var dt))
                return false;
            range = new DateRangeFilter(null, dt.AddDays(1));
            return true;
        }

        if (v.StartsWith('>'))
        {
            if (!TryParseIsoDate(v[1..], out var dt))
                return false;
            range = new DateRangeFilter(dt.AddDays(1), null);
            return true;
        }

        if (v.StartsWith('<'))
        {
            if (!TryParseIsoDate(v[1..], out var dt))
                return false;
            range = new DateRangeFilter(null, dt);
            return true;
        }

        if (TryParseIsoDate(v, out var exact))
        {
            range = new DateRangeFilter(exact, exact.AddDays(1));
            return true;
        }

        return false;
    }

    private static bool TryParseIsoDate(string value, out DateTime utcDate)
    {
        if (DateTime.TryParseExact(
                value.Trim(),
                ["yyyy-MM-dd", "yyyy-MM", "yyyy"],
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out utcDate))
        {
            return true;
        }

        utcDate = default;
        return false;
    }
}

public static class SearchQueryEvaluator
{
    public static bool MatchesMetadata(in FileSystemEntry entry, ParsedSearchQuery query)
    {
        if (!SearchQueryParser.MatchesTypeCategory(entry, query.TypeFilter))
            return false;

        if (query.Extensions.Count > 0)
        {
            var matchedExt = false;
            for (var i = 0; i < query.Extensions.Count; i++)
            {
                if (string.Equals(entry.Extension, query.Extensions[i], StringComparison.OrdinalIgnoreCase))
                {
                    matchedExt = true;
                    break;
                }
            }

            if (!matchedExt)
                return false;
        }

        for (var i = 0; i < query.ExcludedExtensions.Count; i++)
        {
            if (string.Equals(entry.Extension, query.ExcludedExtensions[i], StringComparison.OrdinalIgnoreCase))
                return false;
        }

        for (var i = 0; i < query.SizeFilters.Count; i++)
        {
            if (entry.IsDirectory || !query.SizeFilters[i].Matches(entry.SizeBytes))
                return false;
        }

        for (var i = 0; i < query.ModifiedFilters.Count; i++)
        {
            var utc = entry.ModifiedUtc.Kind == DateTimeKind.Utc
                ? entry.ModifiedUtc
                : entry.ModifiedUtc.ToUniversalTime();
            if (!query.ModifiedFilters[i].Matches(utc))
                return false;
        }

        for (var i = 0; i < query.Exclusions.Count; i++)
        {
            var ex = query.Exclusions[i];
            if (entry.Name.Contains(ex, StringComparison.OrdinalIgnoreCase))
                return false;
        }

        return true;
    }

    public static bool MatchesName(
        in FileSystemEntry entry,
        ParsedSearchQuery query,
        string? relativePath = null,
        bool enableFuzzy = true)
    {
        var name = entry.Name.AsSpan();
        var rel = relativePath is not null ? relativePath.AsSpan() : ReadOnlySpan<char>.Empty;
        var orig = entry.OriginalPath is { Length: > 0 } o ? o.AsSpan() : ReadOnlySpan<char>.Empty;

        for (var i = 0; i < query.Phrases.Count; i++)
        {
            var phrase = query.Phrases[i].AsSpan();
            if (!ContainsIgnoreCase(name, phrase)
                && !ContainsIgnoreCase(rel, phrase)
                && !ContainsIgnoreCase(orig, phrase))
            {
                return false;
            }
        }

        for (var i = 0; i < query.Globs.Count; i++)
        {
            var glob = query.Globs[i].AsSpan();
            if (!GlobMatcher.IsMatch(name, glob)
                && (rel.IsEmpty || !GlobMatcher.IsMatch(rel, glob))
                && (orig.IsEmpty || !GlobMatcher.IsMatch(orig, glob)))
            {
                return false;
            }
        }

        for (var i = 0; i < query.Terms.Count; i++)
        {
            var term = query.Terms[i].AsSpan();
            var matched = ContainsIgnoreCase(name, term)
                          || ContainsIgnoreCase(rel, term)
                          || ContainsIgnoreCase(orig, term)
                          || (enableFuzzy && IsFuzzySubsequence(name, term));
            if (!matched)
                return false;
        }

        return true;
    }

    public static bool MatchesEntry(
        in FileSystemEntry entry,
        ParsedSearchQuery query,
        string? relativePath = null,
        bool enableFuzzy = true)
    {
        if (query.IsEmpty)
            return true;

        return MatchesMetadata(entry, query)
               && MatchesName(entry, query, relativePath, enableFuzzy);
    }

    /// <summary>
    /// Case-insensitive ordered subsequence probe (fuzzy match) for typo-tolerant file name filtering.
    /// Requires at least 2 characters and caps the total gap ratio so unrelated long names do not match.
    /// </summary>
    public static bool IsFuzzySubsequence(ReadOnlySpan<char> text, ReadOnlySpan<char> pattern)
    {
        if (pattern.Length < 2 || pattern.Length > text.Length)
            return false;

        var p = 0;
        var firstHit = -1;
        var lastHit = -1;

        for (var t = 0; t < text.Length && p < pattern.Length; t++)
        {
            if (char.ToLowerInvariant(text[t]) == char.ToLowerInvariant(pattern[p]))
            {
                if (firstHit < 0)
                    firstHit = t;
                lastHit = t;
                p++;
            }
        }

        if (p < pattern.Length)
            return false;

        var spanLength = lastHit - firstHit + 1;
        return spanLength <= pattern.Length * 3;
    }

    private static bool ContainsIgnoreCase(ReadOnlySpan<char> haystack, ReadOnlySpan<char> needle)
        => !haystack.IsEmpty && !needle.IsEmpty && haystack.Contains(needle, StringComparison.OrdinalIgnoreCase);
}
