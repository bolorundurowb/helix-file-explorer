using HelixExplorer.Core.Search;

namespace HelixExplorer.Core.Tests.Search;

public sealed class SearchStreamingTests
{
    [Fact]
    public void FindNameHighlights_shouldMergeOverlappingSpansAndSplitDisplayName()
    {
        var query = SearchQueryParser.Parse("\"quarterly report\"");
        var highlights = SearchMatchHighlighter.FindNameHighlights("2026 Quarterly Report Final.pdf", query);

        highlights.Count.Must().Be(1);
        highlights[0].Start.Must().Be(5);
        highlights[0].Length.Must().Be(16);

        var (before, match, after) = SearchMatchHighlighter.SplitFirstHighlight("2026 Quarterly Report Final.pdf", highlights);
        before.Must().Be("2026 ");
        match.Must().Be("Quarterly Report");
        after.Must().Be(" Final.pdf");
    }

    [Fact]
    public async Task FindSnippetAsync_shouldReturnBoundedLineContextAndSkipOversizedOrBinaryFiles()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"helix-snippet-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var textPath = Path.Combine(tempDir, "notes.txt");
            await File.WriteAllTextAsync(
                textPath,
                "Header line\nSecond line\nThe quarterly revenue forecast exceeded targets in Lagos.\nClosing line");

            var snippet = await FileContentSearcher.FindSnippetAsync(textPath, "forecast", maxBytes: 1024 * 64, maxSnippetLength: 80);
            snippet.Must().NotBeNull();
            snippet!.LineNumber.Must().Be(3);
            snippet.Text.Must().Contain("forecast");
            snippet.Text.Length.Must().BeLessThanOrEqualTo(82);

            var oversized = await FileContentSearcher.FindSnippetAsync(textPath, "forecast", maxBytes: 10);
            oversized.Must().BeNull();

            var binaryPath = Path.Combine(tempDir, "data.txt");
            await File.WriteAllBytesAsync(binaryPath, [0x00, 0x01, 0x02, (byte)'f', (byte)'o', (byte)'r', (byte)'e', (byte)'c', (byte)'a', (byte)'s', (byte)'t']);
            var binaryHit = await FileContentSearcher.FindSnippetAsync(binaryPath, "forecast", maxBytes: 1024);
            binaryHit.Must().BeNull();
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }
}
