using HelixExplorer.Core.Models;
using HelixExplorer.Core.Search;

namespace HelixExplorer.Core.Tests.Search;

public sealed class SearchQueryParserTests
{
    private static readonly DateTime FixedNow = new(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Parse_shouldExtractQuotedPhrasesTypedFiltersExclusionsAndRoundTripChipRemoval()
    {
        var raw = "\"quarterly report\" type:document ext:pdf size:>1mb modified:today -draft";

        var parsed = SearchQueryParser.Parse(raw, FixedNow);

        parsed.HasErrors.Must().BeFalse();
        parsed.Phrases.Count.Must().Be(1);
        parsed.Phrases[0].Must().Be("quarterly report");
        parsed.TypeFilter.Must().Be(SearchEntryTypeFilter.Document);
        parsed.Extensions.Count.Must().Be(1);
        parsed.Extensions[0].Must().Be(".pdf");
        parsed.SizeFilters.Count.Must().Be(1);
        parsed.ModifiedFilters.Count.Must().Be(1);
        parsed.Exclusions.Count.Must().Be(1);
        parsed.Exclusions[0].Must().Be("draft");
        parsed.Chips.Count.Must().Be(6);

        // Removing the size chip preserves the quoted phrase and all other filters cleanly.
        var sizeChip = parsed.Chips.Single(c => c.Kind == SearchFilterChipKind.Size);
        var updated = SearchQueryParser.RemoveChip(raw, sizeChip);
        var reparsed = SearchQueryParser.Parse(updated, FixedNow);

        updated.Must().Contain("\"quarterly report\"");
        reparsed.Phrases[0].Must().Be("quarterly report");
        reparsed.SizeFilters.Count.Must().Be(0);
        reparsed.Chips.Count.Must().Be(5);
    }

    [Fact]
    public void Parse_shouldReportClearDiagnostics_whenSyntaxIsInvalid()
    {
        var unterminated = SearchQueryParser.Parse("\"unterminated phrase", FixedNow);
        unterminated.HasErrors.Must().BeTrue();
        unterminated.FirstErrorMessage.Must().Contain("Unterminated quote");

        var badSize = SearchQueryParser.Parse("size:>notanumber", FixedNow);
        badSize.HasErrors.Must().BeTrue();
        badSize.FirstErrorMessage.Must().Contain("Invalid size filter");

        var badDate = SearchQueryParser.Parse("modified:someday", FixedNow);
        badDate.HasErrors.Must().BeTrue();
        badDate.FirstErrorMessage.Must().Contain("Invalid date filter");

        var badType = SearchQueryParser.Parse("type:spaceship", FixedNow);
        badType.HasErrors.Must().BeTrue();
        badType.FirstErrorMessage.Must().Contain("Unknown type");
    }

    [Fact]
    public void MatchesEntry_shouldEvaluateTypedFiltersFuzzyNamesAndExclusions()
    {
        var pdf = new FileSystemEntry(@"C:\Docs\quarterly report final.pdf", "quarterly report final.pdf", false, 3L * 1024 * 1024, FixedNow.AddHours(-2), ".pdf", false);
        var draftPdf = new FileSystemEntry(@"C:\Docs\quarterly report draft.pdf", "quarterly report draft.pdf", false, 3L * 1024 * 1024, FixedNow.AddHours(-2), ".pdf", false);
        var tinyPdf = new FileSystemEntry(@"C:\Docs\quarterly report.pdf", "quarterly report.pdf", false, 2048, FixedNow.AddHours(-2), ".pdf", false);
        var oldPhoto = new FileSystemEntry(@"C:\Docs\holiday.png", "holiday.png", false, 5L * 1024 * 1024, FixedNow.AddDays(-60), ".png", false);

        var query = SearchQueryParser.Parse("\"quarterly report\" type:document ext:pdf size:>1mb modified:today -draft", FixedNow);

        SearchQueryEvaluator.MatchesEntry(pdf, query).Must().BeTrue();
        SearchQueryEvaluator.MatchesEntry(draftPdf, query).Must().BeFalse();
        SearchQueryEvaluator.MatchesEntry(tinyPdf, query).Must().BeFalse();
        SearchQueryEvaluator.MatchesEntry(oldPhoto, query).Must().BeFalse();

        // Fuzzy subsequence matching finds typo-tolerant filenames.
        var fuzzyQuery = SearchQueryParser.Parse("qrtly", FixedNow);
        SearchQueryEvaluator.MatchesEntry(pdf, fuzzyQuery, enableFuzzy: true).Must().BeTrue();
        SearchQueryEvaluator.MatchesEntry(oldPhoto, fuzzyQuery, enableFuzzy: true).Must().BeFalse();
    }
}
