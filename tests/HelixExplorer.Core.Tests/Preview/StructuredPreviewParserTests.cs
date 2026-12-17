using System.Text;
using HelixExplorer.Core.Preview;

namespace HelixExplorer.Core.Tests.Preview;

public sealed class StructuredPreviewParserTests
{
    [Fact]
    public void Parse_shouldRenderMarkdownBlocksWithoutRemoteFetch_whenGivenLocalMarkdown()
    {
        var markdown = "# Architecture\n\nSee ![diagram](https://example.com/remote.png) and [docs](https://example.com).\n\n- Fast\n- Portable\n\n```csharp\nvar x = 42;\n```";

        var doc = StructuredPreviewParser.Parse("README.md", Encoding.UTF8.GetBytes(markdown));

        doc.Kind.Must().Be(PreviewContentKind.Markdown);
        doc.EncodingName.Must().Be("ASCII");
        doc.MarkdownBlocks.Must().NotBeNull();
        doc.MarkdownBlocks!.Any(b => b.Kind == MarkdownBlockKind.Heading1 && b.Text == "Architecture").Must().BeTrue();
        doc.MarkdownBlocks!.Any(b => b.Kind == MarkdownBlockKind.Paragraph && b.Text.Contains("[Image: diagram]") && !b.Text.Contains("https://")).Must().BeTrue();
        doc.MarkdownBlocks!.Any(b => b.Kind == MarkdownBlockKind.CodeBlock && b.Text.Contains("var x = 42;")).Must().BeTrue();
    }

    [Fact]
    public void Parse_shouldProduceCollapsibleTree_whenJsonIsValid()
    {
        var json = """{"app":"Helix","features":["preview","split"],"version":2}""";

        var doc = StructuredPreviewParser.Parse("config.json", Encoding.UTF8.GetBytes(json));

        doc.Kind.Must().Be(PreviewContentKind.Json);
        doc.JsonNodes.Must().NotBeNull();
        doc.JsonNodes!.Count.Must().Be(1);
        doc.JsonNodes[0].Children.Count.Must().Be(3);
    }

    [Fact]
    public void Parse_shouldFallBackToPlainTextWithNotice_whenJsonIsMalformed()
    {
        var brokenJson = "{\n  \"name\": \"Helix\",\n  \"broken\": [1, 2,\n}";

        var doc = StructuredPreviewParser.Parse("broken.json", Encoding.UTF8.GetBytes(brokenJson));

        doc.Kind.Must().Be(PreviewContentKind.Text);
        doc.JsonNodes.Must().BeNull();
        doc.FallbackNotice.Must().NotBeNull();
        doc.FallbackNotice!.Contains("Malformed JSON").Must().BeTrue();
        doc.Lines.Count.Must().Be(4);
    }

    [Fact]
    public void Parse_shouldParseQuotedFieldsAndEscapedQuotes_whenGivenCsv()
    {
        var csv = "Name,Role,Notes\r\n\"Ada, Lovelace\",Engineer,\"Said \"\"Hello\"\"\"\r\nTuring,Mathematician,Enigma";

        var doc = StructuredPreviewParser.Parse("team.csv", Encoding.UTF8.GetBytes(csv));

        doc.Kind.Must().Be(PreviewContentKind.Csv);
        doc.CsvTable.Must().NotBeNull();
        doc.CsvTable!.Headers.Must().BeEquivalentTo(["Name", "Role", "Notes"]);
        doc.CsvTable.Rows.Count.Must().Be(2);
        doc.CsvTable.Rows[0][0].Must().Be("Ada, Lovelace");
        doc.CsvTable.Rows[0][2].Must().Be("Said \"Hello\"");
    }

    [Fact]
    public void Parse_shouldRejectXmlExternalEntitiesAndFallBackSafely_whenXmlHasDtd()
    {
        var xml = "<?xml version=\"1.0\"?><!DOCTYPE foo [<!ENTITY xxe SYSTEM \"file:///etc/passwd\">]><root>&xxe;</root>";

        var doc = StructuredPreviewParser.Parse("unsafe.xml", Encoding.UTF8.GetBytes(xml));

        doc.Kind.Must().Be(PreviewContentKind.Code);
        doc.FallbackNotice.Must().NotBeNull();
        doc.FallbackNotice!.Contains("XML warning").Must().BeTrue();
    }

    [Fact]
    public void Parse_shouldProduceBoundedHexDump_whenInputIsBinary()
    {
        var bytes = new byte[5_000];
        for (var i = 0; i < bytes.Length; i++)
            bytes[i] = (byte)(i % 256);

        var doc = StructuredPreviewParser.Parse("firmware.bin", bytes);

        doc.Kind.Must().Be(PreviewContentKind.Hex);
        doc.EncodingName.Must().Be("Binary");
        doc.IsTruncated.Must().BeTrue();
        doc.Lines.Count.Must().Be(StructuredPreviewParser.MaxHexBytes / 16);
        doc.Lines[0].RawText.StartsWith("00000000  00 01 02 03", StringComparison.Ordinal).Must().BeTrue();
    }

    [Fact]
    public void DecodeText_shouldDetectUtf16AndUtf8BomEncodings()
    {
        var utf8Bom = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes("hello")).ToArray();
        var utf16Le = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("hello")).ToArray();

        var (_, utf8Name) = StructuredPreviewParser.DecodeText(utf8Bom);
        var (_, utf16Name) = StructuredPreviewParser.DecodeText(utf16Le);

        utf8Name.Must().Be("UTF-8 BOM");
        utf16Name.Must().Be("UTF-16 LE");
    }

    [Fact]
    public void FindMatchingLines_shouldReturnMatchingLineNumbersCaseInsensitively()
    {
        var code = "public sealed class Sample\n{\n    public int Value => 42;\n}";
        var doc = StructuredPreviewParser.Parse("Sample.cs", Encoding.UTF8.GetBytes(code));

        var matches = StructuredPreviewParser.FindMatchingLines(doc.Lines, "PUBLIC");

        matches.Must().BeEquivalentTo([1, 3]);
        doc.Lines[0].Tokens.Any(t => t.Kind == CodeTokenKind.Keyword && t.Text == "public").Must().BeTrue();
    }
}
